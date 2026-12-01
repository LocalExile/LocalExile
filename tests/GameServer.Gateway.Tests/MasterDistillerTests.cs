using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class MasterDistillerTests
{
    internal static async Task Non_channelled_skill_consumes_qualifying_bismuth_diamond_and_amethyst_charges_and_grants_bonuses()
    {
        var clock = new TestClock { At = 10 };
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        player.Connection.LockstepClient = false;
        player.Connection.PlayerObjectCreated = true;

        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        bool cannotCrit = false;
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (!ReferenceEquals(owner, player)) return stats;
            var updated = new Dictionary<uint, int>(stats)
            {
                [Stat.PathfinderSkillsConsumeXChargesFromABismuthDiamondOrAmethystFlask] = 3,
                [Stat.PathfinderSkillsPenetrateElementalResistancesPctIfChargesConsumedFromBismuthFlask] = 25,
                [Stat.PathfinderSkillsCriticalStrikeChancePlusPctIfChargesConsumedFromDiamondFlask] = 250,
                [Stat.PathfinderSkillsPhysicalDamagePctToAddAsChaosIfChargesConsumedFromAmethystFlask] = 37,
            };
            if (cannotCrit) updated[Stat.GlobalCannotCrit] = 1;
            return updated;
        });

        var packets = new List<byte[]>();
        var outgoing = Program.Outgoing;
        Program.Outgoing = (p, bytes) =>
        {
            if (ReferenceEquals(p, player)) lock (packets) packets.Add(bytes.ToArray());
            else outgoing?.Invoke(p, bytes);
        };
        try
        {
            var items = Game.ItemsOf(player);
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);

            ushort skill = Assert.Single(fixture.Equip(("Purifying Flame", 20)));
            Game.RecomputePoolsAndSpeed(player);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));

            // Baseline scope checks before any flask charge consumption.
            var baselineInputs = Game.SupportedHitInputsFor(player, skill)!;
            int baselineChaosGain = baselineInputs.Conversion.GainPercent(DamageType.Physical, DamageType.Chaos);
            var baselineStats = Game.SupportedSkill(player, skill).Stats;
            var baselinePen = Penetration.Of(Game.CharacterPlayerStats(player), Program.Stats, attack: false, baselineStats);
            int baselineCritChance = Game.SupportedCriticalChanceFor(player, skill, release: true);
            int baselineCritStat = baselineStats.GetValueOrDefault(Stat.CriticalStrikeChancePlusPct);

            // Scope verification for Master Distiller bonuses across hit conversion, penetration, and crit chance.
            using (new Game.MasterDistillerScope(new(player, skill, new(25, 250, 37))))
            {
                var distilledInputs = Game.SupportedHitInputsFor(player, skill)!;
                Assert.Equal(baselineChaosGain + 37,
                    distilledInputs.Conversion.GainPercent(DamageType.Physical, DamageType.Chaos));
                var distilledStats = Game.SupportedSkill(player, skill).Stats;
                var distilledPen = Penetration.Of(Game.CharacterPlayerStats(player), Program.Stats, attack: false, distilledStats);
                Assert.Equal(baselinePen.Fire + 25, distilledPen.Fire);
                Assert.Equal(baselinePen.Cold + 25, distilledPen.Cold);
                Assert.Equal(baselinePen.Lightning + 25, distilledPen.Lightning);
                Assert.Equal(baselineCritStat + 250, distilledStats.GetValueOrDefault(Stat.CriticalStrikeChancePlusPct));
                Assert.True(Game.SupportedCriticalChanceFor(player, skill, release: true) > baselineCritChance);
            }

            // Compare actual combat damage through CastGemSkill -> SpatialSpellReleases -> AreaSkillHitForUse
            // with GlobalCannotCrit active so damage variance stays strictly ordered by penetration + phys-as-chaos.
            cannotCrit = true;
            var baselineMonster = SpawnTarget(player, 901, (112, 100));
            Assert.True(await Game.CastGemSkill(player, skill, (100, 100), (112, 100)));
            Step(2.0);
            await Drain(fixture.Session);
            uint baselineDamage = baselineMonster.MaxLife - baselineMonster.Life;
            Assert.True(baselineDamage > 0);
            player.Area.Monsters.Remove(901);

            // Equip one under-charged Bismuth (slot 0, 2 charges < 3) plus qualifying Bismuth (slot 1), Diamond (slot 2), Amethyst (slot 3).
            var bismuthType = Program.Items.Find("Bismuth Flask")!;
            var diamondType = Program.Items.Find("Diamond Flask")!;
            var amethystType = Program.Items.Find("Amethyst Flask")!;
            uint lowBismuthId = items.Add(PlayerInventories.Flask, 0, 0, ItemCatalog.Create(bismuthType) with { Charges = 2 })!.Id;
            uint bismuthId = items.Add(PlayerInventories.Flask, 1, 0, ItemCatalog.Create(bismuthType) with { Charges = 10 })!.Id;
            uint diamondId = items.Add(PlayerInventories.Flask, 2, 0, ItemCatalog.Create(diamondType) with { Charges = 10 })!.Id;
            uint amethystId = items.Add(PlayerInventories.Flask, 3, 0, ItemCatalog.Create(amethystType) with { Charges = 10 })!.Id;

            lock (packets) packets.Clear();
            var distilledMonster = SpawnTarget(player, 902, (112, 100));
            Assert.True(await Game.CastGemSkill(player, skill, (100, 100), (112, 100)));
            await Drain(fixture.Session);

            // Slot 0 (< 3 charges) untouched; slots 1, 2, 3 independently deducted by 3 and synced via 0x00c6.
            Assert.Equal(2, items.Items(PlayerInventories.Flask).Single(f => f.Id == lowBismuthId).Item.Charges);
            Assert.Equal(7, items.Items(PlayerInventories.Flask).Single(f => f.Id == bismuthId).Item.Charges);
            Assert.Equal(7, items.Items(PlayerInventories.Flask).Single(f => f.Id == diamondId).Item.Charges);
            Assert.Equal(7, items.Items(PlayerInventories.Flask).Single(f => f.Id == amethystId).Item.Charges);

            byte[] expectedChargeSync =
            [
                .. InstanceItems.FlaskCharges(bismuthId, 7),
                .. InstanceItems.FlaskCharges(diamondId, 7),
                .. InstanceItems.FlaskCharges(amethystId, 7),
            ];
            byte[][] sentPackets;
            lock (packets) sentPackets = [.. packets];
            Assert.Contains(sentPackets, p => p.AsSpan().IndexOf(expectedChargeSync) >= 0);

            Step(2.0);
            await Drain(fixture.Session);
            uint distilledDamage = distilledMonster.MaxLife - distilledMonster.Life;
            Assert.True(distilledDamage > baselineDamage);
        }
        finally
        {
            Program.Outgoing = outgoing;
            Game.AreaUpdateContext.Value = previous;
        }

        void Step(double seconds)
        {
            clock.At += seconds;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
        }

        static async Task Drain(Game.ProjectileSession session)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Enqueue(() => { done.SetResult(); return Task.CompletedTask; });
            await done.Task;
        }
    }

    internal static async Task Channelled_and_insufficient_charge_flasks_are_not_consumed_and_lowest_slot_is_chosen()
    {
        var clock = new TestClock { At = 10 };
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        player.Connection.LockstepClient = false;
        player.Connection.PlayerObjectCreated = true;

        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
            !ReferenceEquals(owner, player) ? stats : new Dictionary<uint, int>(stats)
            {
                [Stat.PathfinderSkillsConsumeXChargesFromABismuthDiamondOrAmethystFlask] = 3,
                [Stat.PathfinderSkillsPenetrateElementalResistancesPctIfChargesConsumedFromBismuthFlask] = 25,
                [Stat.PathfinderSkillsCriticalStrikeChancePlusPctIfChargesConsumedFromDiamondFlask] = 250,
                [Stat.PathfinderSkillsPhysicalDamagePctToAddAsChaosIfChargesConsumedFromAmethystFlask] = 37,
            });
        try
        {
            var items = Game.ItemsOf(player);
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);

            var bismuthType = Program.Items.Find("Bismuth Flask")!;
            var diamondType = Program.Items.Find("Diamond Flask")!;
            var amethystType = Program.Items.Find("Amethyst Flask")!;
            uint bismuth1 = items.Add(PlayerInventories.Flask, 0, 0, ItemCatalog.Create(bismuthType) with { Charges = 10 })!.Id;
            uint diamond = items.Add(PlayerInventories.Flask, 1, 0, ItemCatalog.Create(diamondType) with { Charges = 10 })!.Id;
            uint amethyst = items.Add(PlayerInventories.Flask, 2, 0, ItemCatalog.Create(amethystType) with { Charges = 10 })!.Id;
            uint bismuth2 = items.Add(PlayerInventories.Flask, 3, 0, ItemCatalog.Create(bismuthType) with { Charges = 10 })!.Id;

            // Channelled skill does not consume charges from any qualifying flask.
            ushort channelSkill = Assert.Single(fixture.Equip(("Lightning Tendrils", 20)));
            Game.RecomputePoolsAndSpeed(player);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            Assert.True(await Game.CastGemSkill(player, channelSkill, (100, 100), (112, 100)));
            Assert.Equal(10, items.Items(PlayerInventories.Flask).Single(f => f.Id == bismuth1).Item.Charges);
            Assert.Equal(10, items.Items(PlayerInventories.Flask).Single(f => f.Id == diamond).Item.Charges);
            Assert.Equal(10, items.Items(PlayerInventories.Flask).Single(f => f.Id == amethyst).Item.Charges);
            Assert.Equal(10, items.Items(PlayerInventories.Flask).Single(f => f.Id == bismuth2).Item.Charges);
            Game.ChannelReleased(player, clock.At);

            // Non-channelled skill consumes only from the lowest-slot qualifying flask per base type.
            player.PlayerMana = 10000;
            items.Change(PlayerInventories.Flask, diamond, i => i with { Charges = 2 });
            ushort nonChannelSkill = Assert.Single(fixture.Equip(("Purifying Flame", 20)));
            Game.RecomputePoolsAndSpeed(player);
            Assert.True(await Game.CastGemSkill(player, nonChannelSkill, (100, 100), (112, 100)));
            Assert.Equal(7, items.Items(PlayerInventories.Flask).Single(f => f.Id == bismuth1).Item.Charges);
            Assert.Equal(2, items.Items(PlayerInventories.Flask).Single(f => f.Id == diamond).Item.Charges);
            Assert.Equal(7, items.Items(PlayerInventories.Flask).Single(f => f.Id == amethyst).Item.Charges);
            Assert.Equal(10, items.Items(PlayerInventories.Flask).Single(f => f.Id == bismuth2).Item.Charges);
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    internal static async Task Master_distiller_avoids_synchronous_saves_and_cancelled_cast_charges()
    {
        var clock = new TestClock { At = 10 };
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        player.Connection.LockstepClient = false;
        player.Connection.PlayerObjectCreated = true;

        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
            !ReferenceEquals(owner, player) ? stats : new Dictionary<uint, int>(stats)
            {
                [Stat.PathfinderSkillsConsumeXChargesFromABismuthDiamondOrAmethystFlask] = 3,
                [Stat.PathfinderSkillsPenetrateElementalResistancesPctIfChargesConsumedFromBismuthFlask] = 25,
                [Stat.PathfinderSkillsCriticalStrikeChancePlusPctIfChargesConsumedFromDiamondFlask] = 250,
                [Stat.PathfinderSkillsPhysicalDamagePctToAddAsChaosIfChargesConsumedFromAmethystFlask] = 37,
            });
        try
        {
            var items = Game.ItemsOf(player);
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);

            uint bismuth = items.Add(PlayerInventories.Flask, 0, 0, ItemCatalog.Create(Program.Items.Find("Bismuth Flask")!) with { Charges = 10 })!.Id;
            uint diamond = items.Add(PlayerInventories.Flask, 1, 0, ItemCatalog.Create(Program.Items.Find("Diamond Flask")!) with { Charges = 10 })!.Id;
            uint amethyst = items.Add(PlayerInventories.Flask, 2, 0, ItemCatalog.Create(Program.Items.Find("Amethyst Flask")!) with { Charges = 10 })!.Id;

            ushort skill = Assert.Single(fixture.Equip(("Purifying Flame", 20)));
            Game.RecomputePoolsAndSpeed(player);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));

            // A cast whose action token is already superseded must not consume flask charges.
            player.ActionCount = 5;
            Assert.False(await Game.CastGemSkill(player, skill, (100, 100), (112, 100), actionToken: 4));
            Assert.Equal(10, items.Items(PlayerInventories.Flask).Single(f => f.Id == bismuth).Item.Charges);
            Assert.Equal(10, items.Items(PlayerInventories.Flask).Single(f => f.Id == diamond).Item.Charges);
            Assert.Equal(10, items.Items(PlayerInventories.Flask).Single(f => f.Id == amethyst).Item.Charges);

            // A valid cast must deduct charges via ChangeUnsaved without bumping Changes (synchronous Persist / stat invalidation).
            long changesBefore = items.Changes;
            Assert.True(await Game.CastGemSkill(player, skill, (100, 100), (112, 100), actionToken: 5));
            Assert.Equal(7, items.Items(PlayerInventories.Flask).Single(f => f.Id == bismuth).Item.Charges);
            Assert.Equal(7, items.Items(PlayerInventories.Flask).Single(f => f.Id == diamond).Item.Charges);
            Assert.Equal(7, items.Items(PlayerInventories.Flask).Single(f => f.Id == amethyst).Item.Charges);
            Assert.Equal(changesBefore, items.Changes);
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    internal static void Master_distiller_stacks_phys_as_chaos_with_existing_character_gain_on_default_and_ranged_attacks()
    {
        var clock = new TestClock { At = 10 };
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.ProjectileRuntimeState = fixture.Session;
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
            !ReferenceEquals(owner, player) ? stats : new Dictionary<uint, int>(stats)
            {
                [Stat.PhysicalDamagePctToAddAsChaos] = 15,
            });
        try
        {
            var items = Game.ItemsOf(player);
            foreach (var w in items.Items(PlayerInventories.Weapon1).ToArray())
                items.Remove(PlayerInventories.Weapon1, w.Id);
            var bowType = Program.Items.Find("Short Bow")!;
            items.Add(PlayerInventories.Weapon1, 0, 0, ItemCatalog.Create(bowType));
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            Game.RecomputePoolsAndSpeed(player);

            var baseCharacter = Game.CharacterPlayerStats(player);
            var meleeStats = Game.WithDefaultAttackDamageBonuses(baseCharacter, 0, 37);
            var own = new Dictionary<uint, int>();
            Game.AddMasterDistillerStats(own, new(25, 250, 37));
            var meleeConversion = DamageStats.Conversion(meleeStats, own.Select(kv => (kv.Key, kv.Value)), Program.Stats, attack: true);
            Assert.Equal(52, meleeConversion.GainPercent(DamageType.Physical, DamageType.Chaos));

            var baselineShot = (ProjectileOffense)Game.CaptureOrdinaryRangedProjectile(player, fixture.Session,
                (120, 100), OrdinaryRangedAttack.Arrow, 1, new SkillCriticalRoll(0), null).Payload!;
            var distilledShot = (ProjectileOffense)Game.CaptureOrdinaryRangedProjectile(player, fixture.Session,
                (120, 100), OrdinaryRangedAttack.Arrow, 1, new SkillCriticalRoll(0), null,
                new Game.MasterDistillerBonus(25, 250, 37)).Payload!;
            Assert.True(baselineShot.Hit[DamageType.Chaos].Min > 0);
            Assert.True(distilledShot.Hit[DamageType.Chaos].Min > baselineShot.Hit[DamageType.Chaos].Min * 3,
                $"Expected distilled chaos ({distilledShot.Hit[DamageType.Chaos].Min}) > 3x baseline ({baselineShot.Hit[DamageType.Chaos].Min})");
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    internal static async Task Master_distiller_propagates_to_scheduled_runtime_skills_and_brands()
    {
        var clock = new TestClock { At = 10 };
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        player.Connection.LockstepClient = false;
        player.Connection.PlayerObjectCreated = true;

        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        using var statSub = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
            !ReferenceEquals(owner, player) ? stats : new Dictionary<uint, int>(stats)
            {
                [Stat.PathfinderSkillsConsumeXChargesFromABismuthDiamondOrAmethystFlask] = 3,
                [Stat.PathfinderSkillsPenetrateElementalResistancesPctIfChargesConsumedFromBismuthFlask] = 25,
                [Stat.PathfinderSkillsCriticalStrikeChancePlusPctIfChargesConsumedFromDiamondFlask] = 250,
                [Stat.PathfinderSkillsPhysicalDamagePctToAddAsChaosIfChargesConsumedFromAmethystFlask] = 37,
                [Stat.GlobalCannotCrit] = 1,
            });
        try
        {
            var items = Game.ItemsOf(player);
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);

            // Firestorm schedules impacts via Runtime.Schedule + Enqueue in Firestorm.cs.
            ushort firestormSkill = Assert.Single(fixture.Equip(("Firestorm", 20)));
            Game.RecomputePoolsAndSpeed(player);
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));

            var baselineStorm = SpawnTarget(player, 911, (112, 100));
            Assert.True(await Game.CastGemSkill(player, firestormSkill, (100, 100), (112, 100), targetId: 911));
            Step(2.0);
            await Drain(fixture.Session);
            uint baselineStormDamage = baselineStorm.MaxLife - baselineStorm.Life;
            Assert.True(baselineStormDamage > 0);
            player.Area.Monsters.Remove(911);

            items.Add(PlayerInventories.Flask, 0, 0, ItemCatalog.Create(Program.Items.Find("Bismuth Flask")!) with { Charges = 10 });
            var distilledStorm = SpawnTarget(player, 912, (112, 100));
            Assert.True(await Game.CastGemSkill(player, firestormSkill, (100, 100), (112, 100), targetId: 912));
            Step(2.0);
            await Drain(fixture.Session);
            uint distilledStormDamage = distilledStorm.MaxLife - distilledStorm.Life;
            // With 75% fire res, 25% penetration doubles damage (0.25 -> 0.50), cleanly above Firestorm's impact spread.
            Assert.True(distilledStormDamage > baselineStormDamage * 1.5,
                $"Expected distilled Firestorm damage ({distilledStormDamage}) > 1.5x baseline ({baselineStormDamage})");
            player.Area.Monsters.Remove(912);

            // Storm Brand refreshes its gem source via RefreshBrandSourceLocked on activation ticks.
            ushort brandSkill = Assert.Single(fixture.Equip(("Storm Brand", 20)));
            player.PlayerMana = 10000;
            Game.RecomputePoolsAndSpeed(player);
            SpawnLightningTarget(player, 913, (112, 100));
            Assert.True(await Game.CastGemSkill(player, brandSkill, (100, 100), (112, 100), targetId: 913));
            clock.At += 1.0;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
            await Game.TickBrands(player, clock.At);
            var activeBrand = Assert.Single(Game.ActiveBrandsFor(player));
            Assert.Equal(25, activeBrand.Gem.Stats.GetValueOrDefault(Stat.BasePenetrateElementalResistancesPct));
        }
        finally { Game.AreaUpdateContext.Value = previous; }

        void Step(double seconds)
        {
            clock.At += seconds;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(clock.At));
        }

        static async Task Drain(Game.ProjectileSession session)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Enqueue(() => { done.SetResult(); return Task.CompletedTask; });
            await done.Task;
        }

        static SpawnedMonster SpawnLightningTarget(Player p, uint id, (int X, int Y) at)
        {
            var monster = new SpawnedMonster("lightning target", new(at.X, at.Y, 0), 0, 0, 1_000_000)
            {
                ObjectId = id,
                Hostile = true,
                NoRewards = true,
                EncounterStats = new Dictionary<uint, int>
                {
                    [Stat.BaseLightningDamageResistancePct] = 75,
                },
            };
            p.Area.Monsters[id] = monster;
            p.Area.Grid.Set(new(id), at);
            return monster;
        }
    }

    static SpawnedMonster SpawnTarget(Player player, uint id, (int X, int Y) at)
    {
        var monster = new SpawnedMonster("distiller target", new(at.X, at.Y, 0), 0, 0, 1_000_000)
        {
            ObjectId = id,
            Hostile = true,
            NoRewards = true,
            EncounterStats = new Dictionary<uint, int>
            {
                [Stat.BaseFireDamageResistancePct] = 75,
                [Stat.BaseAdditionalPhysicalDamageReductionPct] = 50,
            },
        };
        player.Area.Monsters[id] = monster;
        player.Area.Grid.Set(new(id), at);
        return monster;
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
