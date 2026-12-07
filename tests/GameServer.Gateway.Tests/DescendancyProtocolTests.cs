using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class DescendancyProtocolTests
{
    [Fact]
    public void The_passive_tree_carries_the_descendancy_row_before_its_node_lists()
    {
        byte[] message = InstanceEntities.CharacterPassives(90, 0x01, [0x2a, 0x29], descendancy: 6);
        Assert.Equal(InstanceEntities.CharacterPassivesId, (ushort)(message[0] << 8 | message[1]));
        Assert.Equal(90, message[8]);
        Assert.Equal(0x01, message[9]);
        Assert.Equal(6, message[10]);
        Assert.Equal(0, message[11]);
    }

    [Fact]
    public void The_descendancy_accept_is_fixed_length_and_needs_a_server_offer()
    {
        Assert.Equal(InstanceWaypoints.DescendancyChosenLength,
            InstanceProtocol.KnownClientLength(InstanceWaypoints.DescendancyChosenId));

        // A client cannot select without a selector the server opened in this area, and must pick the offered row.
        var player = new Player(new(1, "descendancy-admission", 100, 100, 50, 50, null, []), 0, 1)
        {
            Character = { Name = "descendancy-admission-" + Guid.NewGuid().ToString("N") },
        };
        Assert.False(Game.CanSelectDescendancy(player, 6, out _));
        player.Character.OfferedDescendancyRow = 6;
        player.Character.OfferedDescendancyArea = player.Layout.Hash;
        Assert.True(Game.CanSelectDescendancy(player, 6, out _));
        Assert.False(Game.CanSelectDescendancy(player, 5, out _));
        player.Character.OfferedDescendancyArea = 2;
        Assert.False(Game.CanSelectDescendancy(player, 6, out _));

        // Switching between Bloodlines at an altar refunds allocated Bloodline points for free and records the unlock.
        CharacterSaves.SetDescendancy(player.Character.Name, 6, [48836]);
        player.Character.OfferedDescendancyArea = player.Layout.Hash;
        player.Character.DescendancyRow = 6;
        player.Character.DescendancyNodes.Add(48836);
        player.Character.OfferedDescendancyRow = 5;
        Assert.True(Game.CanSelectDescendancy(player, 5, out _));
        Game.SelectDescendancy(player, 5);
        Assert.Equal(5, player.Character.DescendancyRow);
        Assert.Empty(player.Character.DescendancyNodes);
        Assert.Contains((byte)5, player.Character.UnlockedDescendancies);

        // Wildwood rows (1..3) still require refunding points first and their quest unlock flag.
        player.Character.DescendancyRow = 2;
        player.Character.DescendancyNodes.Add(63623);
        player.Character.OfferedDescendancyRow = 3;
        Assert.False(Game.CanSelectDescendancy(player, 3, out _));
        player.Character.DescendancyRow = 0;
        player.Character.DescendancyNodes.Clear();
        Assert.False(Game.CanSelectDescendancy(player, 3, out _));
        player.Character.QuestFlags.Add("AzmeriArePrimalist");
        Assert.True(Game.CanSelectDescendancy(player, 3, out _));
    }

    [Fact]
    public async Task Bloodline_altar_requires_party_presence_at_defeat_and_persists_unlocks()
    {
        string suffix = Guid.NewGuid().ToString("N");
        var instance = new InstanceState();
        var present = new Player(new(1, "bloodline-area", 100, 100, 50, 50, null, []), 1, 1)
        {
            Instance = instance,
            Character = { Name = "BloodlinePresent_" + suffix },
        };
        var latecomer = new Player(new(1, "bloodline-area", 100, 100, 50, 50, null, []), 2, 1)
        {
            Instance = instance,
            Character = { Name = "BloodlineLate_" + suffix },
        };
        byte chaosRow = Game.Descendancies.Find("Trialmaster")!.Index;
        byte oshabiRow = Game.Descendancies.Find("Oshabi")!.Index;

        Assert.False(Game.CanUseBloodlineAltar(present, chaosRow));
        Game.RecordBloodlineDefeat(present, chaosRow);
        Assert.True(Game.CanUseBloodlineAltar(present, chaosRow));
        Assert.False(Game.CanUseBloodlineAltar(latecomer, chaosRow));

        Assert.False(await Game.TryOpenBloodlineAltar(latecomer, chaosRow));
        Assert.Empty(latecomer.Character.UnlockedDescendancies);

        Assert.True(await Game.TryOpenBloodlineAltar(present, chaosRow));
        Assert.Equal(chaosRow, present.Character.OfferedDescendancyRow);
        Assert.Contains(chaosRow, present.Character.UnlockedDescendancies);
        Assert.Contains(chaosRow, CharacterSaves.UnlockedDescendanciesOf(CharacterSaves.Load(present.Character.Name)));

        // Switching to a second Bloodline keeps the first unlock in the save.
        Game.RecordBloodlineDefeat(present, oshabiRow);
        Assert.True(await Game.TryOpenBloodlineAltar(present, oshabiRow));
        Game.SelectDescendancy(present, oshabiRow);
        var saved = CharacterSaves.Load(present.Character.Name)!;
        Assert.Equal(oshabiRow, saved.Descendancy);
        var unlocked = CharacterSaves.UnlockedDescendanciesOf(saved);
        Assert.Contains(chaosRow, unlocked);
        Assert.Contains(oshabiRow, unlocked);

        // Trialmaster's NPCTalk row 2634 ("Chaos Bloodline") parses SendOpenDescendancySelectScreen('Trialmaster').
        var trialmasterTalk = Game.Npcs.TalksOf(Game.Npcs.Find("Metadata/NPC/League/Ultimatum/UltimatumNPC")!)
            .Single(t => t.Row == 2634);
        Assert.Equal("Trialmaster", trialmasterTalk.OpenDescendancyScreen);
        Assert.True(Game.EndsWithScript(trialmasterTalk));

        await VerifyW2BloodlineNotablesAsync();
    }

    sealed class CastClock : IPlayerUpdateSchedule
    {
        public double At = 10;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping) => Task.CompletedTask;
    }

    sealed class DeterministicChanceRandom(int nextValue) : Random
    {
        public override int Next(int maxValue) => Math.Min(nextValue, maxValue - 1);
        public override int Next(int minValue, int maxValue) => Math.Clamp(nextValue, minValue, maxValue - 1);
        public override double NextDouble() => nextValue / 100.0;
    }

    static async Task VerifyW2BloodlineNotablesAsync()
    {
        using var fixture = new TriggeredSummonTests.Fixture();
        var player = fixture.Player;
        var clock = new CastClock { At = 10 };
        var previous = Game.AreaUpdateContext.Value;
        var updates = new PlayerUpdatesState(fixture.Lifetime, clock);
        player.ProjectileRuntimeState = fixture.Session;
        player.Walk.Teleport(100, 100, clock.At);
        player.PlayerUpdatesState = updates;
        Assert.True(player.PlayerUpdatesWorker.TryStart(player, updates.Rules, null, updates, out updates.Generation));
        Game.AreaUpdateContext.Value = updates;

        try
        {
            var items = Game.ItemsOf(player);
            foreach (var existing in items.EquipmentSnapshot().ToArray())
                items.Remove(existing.Row, existing.Item.Id);
            foreach (var existing in items.Items(PlayerInventories.Flask).ToArray())
                items.Remove(PlayerInventories.Flask, existing.Id);

            // 1. Nameless Bloodline: Serpent's Price (12354), Beetle's Price (46649), Toad's Price (44903), Unlight Silhouette (52553).
            byte namelessRow = Game.Descendancies.Find("KingInTheMists")!.Index;
            player.Character.DescendancyRow = namelessRow;

            var amuletType = Program.Items.Find("Coral Amulet")!;
            var amuletItem = ItemCatalog.Create(amuletType) with { Rarity = ItemRarity.Rare };
            var placedAmulet = items.Add(PlayerInventories.Amulet, 0, 0, amuletItem);

            var beltItem = new UniqueCatalog(Program.Items).Create("Mageblood", new Random(5))!;
            var placedBelt = items.Add(PlayerInventories.Belt, 0, 0, beltItem);

            var graniteType = Program.Items.Find("Granite Flask")!;
            var graniteItem = ItemCatalog.Create(graniteType) with { Rarity = ItemRarity.Magic, Charges = 60 };
            var placedGranite = items.Add(PlayerInventories.Flask, 0, 0, graniteItem);

            var fireballGem = Program.Items.FindGem("Fireball")!.Value;
            var fireballItem = ItemCatalog.Create(fireballGem.Type) with
            {
                GemVariant = fireballGem.Variant.Index,
                GemExperience = Program.Items.Gem(fireballGem.Type)!.ExperienceFor(20),
            };
            var helmet = ItemCatalog.Create(Program.Items.Find("Iron Hat")!) with
            {
                Sockets = [new(SocketColour.White, fireballItem)],
                Links = [1],
            };
            items.Add(PlayerInventories.Helmet, 0, 0, helmet);
            Game.RecomputePoolsAndSpeed(player);

            Assert.False(Game.AmuletSlotDisabled(player));
            Assert.False(Game.BeltSlotDisabled(player));
            Assert.False(Game.UtilityFlasksDisabled(player));
            Assert.NotNull(Game.MagebloodBelt(player));
            Assert.NotEmpty(Game.MagebloodSources(player, _ => 0));

            player.Character.DescendancyNodes.Add(12354); // Serpent's Price
            player.Character.DescendancyNodes.Add(46649); // Beetle's Price
            Game.RecomputePoolsAndSpeed(player);
            Assert.True(Game.AmuletSlotDisabled(player));
            Assert.True(Game.BeltSlotDisabled(player));
            Assert.True(Game.IsInactive(player, placedAmulet.Id));
            Assert.True(Game.IsInactive(player, placedBelt.Id));
            Assert.Null(Game.MagebloodBelt(player));
            Assert.NotNull(Game.EquipmentPlacementRefusal(player, PlayerInventories.Amulet, amuletItem));
            Assert.NotNull(Game.EquipmentPlacementRefusal(player, PlayerInventories.Belt, beltItem));

            player.Character.DescendancyNodes.Remove(12354);
            player.Character.DescendancyNodes.Remove(46649);
            Game.RecomputePoolsAndSpeed(player);
            Assert.False(Game.IsInactive(player, placedAmulet.Id));
            Assert.False(Game.IsInactive(player, placedBelt.Id));
            Assert.NotNull(Game.MagebloodBelt(player));

            player.Character.DescendancyNodes.Add(44903); // Toad's Price
            Game.RecomputePoolsAndSpeed(player);
            Assert.True(Game.UtilityFlasksDisabled(player));
            var graniteUtility = Program.Items.UtilityFlaskOf(graniteType)!;
            Assert.False(await Game.UseUtilityFlaskCore(player, 0, placedGranite, graniteType, graniteUtility));
            var disabledStats = Game.CharacterPlayerStats(player);
            Assert.Empty(Game.MagebloodSources(player, k => disabledStats.GetValueOrDefault(k)));
            Assert.Empty(Game.UtilityStats(player, k => disabledStats.GetValueOrDefault(k)));
            player.Character.DescendancyNodes.Remove(44903);

            // Unlight Silhouette (52553): adds 25% of life cost as Chaos damage if < LifeCap, 0 when >= LifeCap.
            var fireballSkill = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "Fireball");
            player.Pools = player.Pools with { Life = 2000, Mana = 2000 };
            player.PlayerLife = 2000;
            player.PlayerMana = 2000;
            Game.RecomputePoolsAndSpeed(player);
            double baselineChaosMax = Game.SupportedHitInputsFor(player, fireballSkill.Id)!.Raw[DamageType.Chaos].Max;

            player.Character.DescendancyNodes.Add(52553);
            Game.RecomputePoolsAndSpeed(player);
            int expectedLifeCost = Game.SupportedStats(player, fireballSkill.Id)[Stat.LifeCost];
            Assert.True(expectedLifeCost > 0);
            double unlightChaosMax = Game.SupportedHitInputsFor(player, fireballSkill.Id)!.Raw[DamageType.Chaos].Max;
            double eff = Game.AddedEffectiveness(player, fireballSkill.Effect, fireballSkill.Level);
            double expectedAddedChaos = Math.Floor(expectedLifeCost * 25 / 100.0) * eff;
            Assert.Equal(baselineChaosMax + expectedAddedChaos, unlightChaosMax, 6);

            player.Pools = player.Pools with { Life = 1 };
            player.PlayerLife = 1;
            double unpayableChaosMax = Game.SupportedHitInputsFor(player, fireballSkill.Id)!.Raw[DamageType.Chaos].Max;
            Assert.Equal(baselineChaosMax, unpayableChaosMax, 6);
            player.Pools = player.Pools with { Life = 2000 };
            player.PlayerLife = 2000;
            player.Character.DescendancyNodes.Clear();

            // 2. Oshabi Bloodline: The Primal Owl (47543) & The Vivid Cat (32216).
            Assert.Equal(1.0, Game.UnleashReoccurrenceMore(0.8, 0, seals: 3, perReoccurrencePct: 5), 6);
            Assert.Equal(0.8 * 1.05, Game.UnleashReoccurrenceMore(0.8, 1, seals: 3, perReoccurrencePct: 5), 6);
            Assert.Equal(0.8 * 1.10, Game.UnleashReoccurrenceMore(0.8, 2, seals: 3, perReoccurrencePct: 5), 6);
            Assert.Equal(0.8 * 1.15, Game.UnleashReoccurrenceMore(0.8, 3, seals: 3, perReoccurrencePct: 5), 6);
            Assert.Equal(1.0, Game.UnleashReoccurrenceMore(0.8, 4, seals: 3, perReoccurrencePct: 5), 6);

            player.Character.DescendancyRow = Game.Descendancies.Find("Oshabi")!.Index;
            player.Character.DescendancyNodes.Add(32216); // The Vivid Cat
            player.Character.Passives.Add(28782); // Mistwalker: 100% Elusive on Crit, +100% Elusive Effect (Initial = 200%)
            Game.RecomputePoolsAndSpeed(player);
            Game.CharacterStatSources(player);
            Assert.True(Game.TryGainElusiveLocked(player, critical: true, kill: false, clock.At, new DeterministicChanceRandom(0)));
            var elusive = Game.ElusiveOf(player);
            Assert.Equal(100, elusive.Minimum);
            Assert.True(elusive.Effect(clock.At + 4.9) > 0);
            Assert.Equal(0, elusive.Effect(clock.At + 5.0));
            // Immediately after removal at 100% effect (clock.At + 5.0), a crit can reapply Elusive; a missed 50% roll keeps Minimum == 0.
            Assert.True(Game.TryGainElusiveLocked(player, critical: true, kill: false, clock.At + 5.0, new DeterministicChanceRandom(99)));
            Assert.Equal(0, elusive.Minimum);
            Assert.True(elusive.Effect(clock.At + 5.0 + 6.0) > 0);
            Game.ClearElusiveLocked(player);
            player.Character.Passives.Clear();
            player.Character.DescendancyNodes.Clear();

            // 3. Aul Bloodline: minimum-charge aura effect conditions (21785 / 43376 / 52349).
            Assert.Equal("grace_aura_effect_+%", StatConditions.PlainOf("grace_aura_effect_+%_while_at_minimum_frenzy_charges"));
            Assert.Equal("determination_aura_effect_+%", StatConditions.PlainOf("determination_aura_effect_+%_while_at_minimum_endurance_charges"));
            Assert.Equal("discipline_aura_effect_+%", StatConditions.PlainOf("discipline_aura_effect_+%_while_at_minimum_power_charges"));

            player.Character.DescendancyRow = Game.Descendancies.Find("Aul")!.Index;
            player.Character.DescendancyNodes.Add(21785); // The King's Might
            player.Character.DescendancyNodes.Add(43376); // The King's Heritage
            player.Character.DescendancyNodes.Add(52349); // The King's Contempt
            var aulZero = Game.CharacterStatSources(player).Stats;
            Assert.Equal(50, aulZero.GetValueOrDefault(Stat.GraceAuraEffectPlusPct));
            Assert.Equal(50, aulZero.GetValueOrDefault(Stat.DeterminationAuraEffectPlusPct));
            Assert.Equal(50, aulZero.GetValueOrDefault(Stat.DisciplineAuraEffectPlusPct));

            var chargesSession = Game.ChargesOf(player);
            chargesSession.Enqueue(new ChargeEvent.Grant(ChargeType.Frenzy, 1, "aul-test"));
            chargesSession.Step(clock.At, Game.CharacterPlayerStats(player).GetValueOrDefault, () => default,
                alive: true, moving: false, inTown: false, new DeterministicChanceRandom(0), false, false);
            var aulFrenzy = Game.CharacterStatSources(player).Stats;
            Assert.Equal(0, aulFrenzy.GetValueOrDefault(Stat.GraceAuraEffectPlusPct));
            Assert.Equal(50, aulFrenzy.GetValueOrDefault(Stat.DeterminationAuraEffectPlusPct));
            Assert.Equal(50, aulFrenzy.GetValueOrDefault(Stat.DisciplineAuraEffectPlusPct));

            // With +3 Minimum charges (min == max == 3), holding 3 charges still satisfies at-minimum.
            player.Character.Passives.Add(1830);
            chargesSession.Enqueue(new ChargeEvent.Grant(ChargeType.Frenzy, 3, "aul-min-equals-max"));
            chargesSession.Step(clock.At, Game.CharacterPlayerStats(player).GetValueOrDefault, () => default,
                alive: true, moving: false, inTown: false, new DeterministicChanceRandom(0), false, false);
            var aulMinAtMax = Game.CharacterStatSources(player).Stats;
            Assert.Equal(50, aulMinAtMax.GetValueOrDefault(Stat.GraceAuraEffectPlusPct));
            player.Character.Passives.Clear();
            player.Character.DescendancyNodes.Clear();

            // 4. Lycia Bloodline: Farewell to Flesh (3872) & Bitter Heresy (27869).
            player.Character.DescendancyRow = Game.Descendancies.Find("Lycia")!.Index;
            player.Character.DescendancyNodes.Add(3872); // Farewell to Flesh
            var hoiType = Program.Items.FindGem("Herald of Ice")!.Value;
            var hoiItem = ItemCatalog.Create(hoiType.Type) with
            {
                GemVariant = hoiType.Variant.Index,
                GemExperience = Program.Items.Gem(hoiType.Type)!.ExperienceFor(20),
            };
            items.Change(PlayerInventories.Helmet, items.Items(PlayerInventories.Helmet).Single().Id, h => h with
            {
                Sockets = [new(SocketColour.White, hoiItem)],
                Links = [1],
            });
            var hoiSkill = Game.GemSkillEffects(player).Single(g => Program.Skills.EffectId(g.Effect) == "HeraldOfIce");
            var skills = Program.Skills;
            var hoiAura = new AuraCatalog.Aura(hoiSkill.Id, hoiSkill.Effect, "HeraldOfIce", "Herald of Ice",
                player.NextBuff++, AuraCatalog.BuffRow("HeraldOfIce"), 0, 2500, Level: 20, IsHerald: true);
            player.Auras[hoiSkill.Id] = hoiAura;
            Game.ReconcileOwnAuras(player);
            Assert.Equal(50, player.Auras[hoiSkill.Id].SecondaryMoreEffectPct);

            int baseCold = Assert.Single(AuraCatalog.RawStats([hoiAura], 0, skills, Program.Stats),
                s => s.Key == Stat.SpellMinimumAddedColdDamage).Value;
            int stackedCold = Assert.Single(AuraCatalog.RawStats([hoiAura with { MoreEffectPct = 50, SecondaryMoreEffectPct = 50 }],
                0, skills, Program.Stats), s => s.Key == Stat.SpellMinimumAddedColdDamage).Value;
            Assert.Equal((int)Math.Round(baseCold * 2.25, MidpointRounding.AwayFromZero), stackedCold);

            var lifeHerald = hoiAura with { ReservesLife = true, ManaPercent = 0, LifePercent = 5000 };
            var lyciaStats = Game.CharacterPlayerStats(player);
            Assert.Equal(1.0, Game.HeraldLifeReservationDamageMore(player, hoiAura, lyciaStats), 6);
            Assert.Equal(1.5, Game.HeraldLifeReservationDamageMore(player, lifeHerald, lyciaStats), 6);

            player.Auras.Clear();
            player.Character.DescendancyNodes.Remove(3872);

            player.Character.DescendancyNodes.Add(27869); // Bitter Heresy
            Game.RecomputePoolsAndSpeed(player);
            var monster = new SpawnedMonster("bitter-heresy", new(100, 100, 0), 0, 0, 1000) { ObjectId = 9001, Hostile = true };
            player.Area.Monsters[9001] = monster;
            player.Area.Grid.Set(new(9001), (100, 100));

            await Game.CreateConsecratedGround(player, (100, 100), 15, 4);
            var created = Assert.Single(player.FlaskGrounds.Grounds);
            Assert.Equal(FlaskGrounds.Kind.ProfaneGround, created.Kind);
            Assert.True(created.InflictsMalediction);
            Assert.True(created.GrantsChaoticMight);

            Game.AdvanceFlaskGrounds(player, updates);
            player.Area.Zones.Update(moved: true);
            Game.AdvanceFlaskGrounds(player, updates);
            Assert.True(monster.HasSourceValue("profane_ground_malediction"));
            Assert.Equal(30, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.PhysicalDamagePctToAddAsChaos));

            clock.At += 5;
            Game.AdvanceFlaskGrounds(player, updates);
            Assert.False(monster.HasSourceValue("profane_ground_malediction"));
            Assert.Equal(0, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.PhysicalDamagePctToAddAsChaos));
            player.Area.Grid.Remove(new(9001));
        }
        finally
        {
            player.PlayerUpdatesWorker.Complete(updates.Rules, null, updates, updates.Generation);
            Game.AreaUpdateContext.Value = previous;
        }
    }
}
