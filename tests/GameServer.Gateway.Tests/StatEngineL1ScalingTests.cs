using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatEngineL1ScalingTests
{
    sealed class TestClock : IPlayerUpdateSchedule
    {
        public double At = 100.0;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }

    static ModCatalog.Mod FindModWithStats(params uint[] statIds) =>
        Program.Items.Mods.All.First(m => statIds.All(id => m.Stats.Any(s => s.Id == id)));

    static ItemMod MakeMod(ModCatalog.Mod mod, params (uint StatId, int Value)[] entries)
    {
        int[] values = new int[mod.Stats.Count];
        for (int i = 0; i < mod.Stats.Count; i++)
        {
            uint statId = mod.Stats[i].Id;
            for (int j = 0; j < entries.Length; j++)
                if (entries[j].StatId == statId)
                {
                    values[i] = entries[j].Value;
                    break;
                }
        }
        return new(ModSection.Explicit, mod.Hash, values);
    }

    static Item SocketedItem(string baseQuery, ItemSocket[] sockets, params ItemMod[] mods)
    {
        var type = Program.Items.Find(baseQuery)!;
        return ItemCatalog.Create(type) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Sockets = sockets,
            Mods = mods,
        };
    }

    static bool TryFindPassiveWithStat(uint statId, out ushort nodeId)
    {
        for (ushort id = 1; id < ushort.MaxValue; id++)
            if (Program.Passives.Find(id) is { IsMastery: false, Stats: { } stats } && stats.Any(s => s.Key == statId))
            {
                nodeId = id;
                return true;
            }
        nodeId = 0;
        return false;
    }

    [Fact]
    public async Task Batch8_dynamic_scaling_and_hot_path_allocation_work_end_to_end()
    {
        await AssertDynamicScalingSocketsInfluencesCorpsesCursesAndPools();
        AssertDynamicScalingHotPathsZeroAllocation();
        AssertTyrantCrownUsesTheStrongestBonusPerStat();
    }

    static void AssertTyrantCrownUsesTheStrongestBonusPerStat()
    {
        using var fixture = new MinionUtilityTests.Fixture();
        var player = fixture.Player;
        uint fire = Stat.GlobalMinimumAddedFireDamage;
        uint cold = Stat.GlobalMinimumAddedColdDamage;
        var crownMod = MakeMod(
            FindModWithStats(Stat.LocalGrantsAuraMinimumAddedFireDamagePerRedSocket, Stat.LocalGrantsAuraMaximumAddedFireDamagePerRedSocket),
            (Stat.LocalGrantsAuraMinimumAddedFireDamagePerRedSocket, 64),
            (Stat.LocalGrantsAuraMaximumAddedFireDamagePerRedSocket, 96));
        var crown = SocketedItem("Magistrate Crown", [new(SocketColour.Red)], crownMod);
        Game.ItemsOf(player).Put(PlayerInventories.Helmet, new(805, 0, 0, crown));
        player.MarkStatsDirty(StatInput.Items);
        Assert.Equal(64, Game.PlayerStat(player, fire));

        const ushort auraId = ushort.MaxValue - 1;
        var ally = new AuraCatalog.Aura(auraId, -1, AuraCatalog.TyrantCrownAlly, "Crown of the Tyrant",
            0, 0, 0, 0, SkillStats: [(fire, 64), (cold, 56)], ExternalEffectPct: 0);
        player.ReceivedAuras[(player.Id + 1, auraId)] = ally;
        Game.MarkPlayerStats(player, PlayerStatStep.Auras);
        Assert.Equal(64, Game.PlayerStat(player, fire));
        Assert.Equal(56, Game.PlayerStat(player, cold));

        player.ReceivedAuras[(player.Id + 2, auraId)] = ally with { SkillStats = [(fire, 80), (cold, 40)] };
        Game.MarkPlayerStats(player, PlayerStatStep.Auras);
        Assert.Equal(80, Game.PlayerStat(player, fire));
        Assert.Equal(56, Game.PlayerStat(player, cold));
    }


    static async Task AssertDynamicScalingSocketsInfluencesCorpsesCursesAndPools()
    {
        // 1. Table-driven per-socket-colour scaling via ItemModStats.Global (The Pariah, Prismatic Eclipse, Scaeva, Crown of the Tyrant).
        var socketCases = new (string Label, string BaseQuery, ItemMod Mod, ItemSocket[] Sockets, (uint Stat, int Expected)[] Expected)[]
        {
            (
                "ThePariah",
                "Unset Ring",
                MakeMod(FindModWithStats(Stat.BaseMaximumLifePerRedSocketOnItem), (Stat.BaseMaximumLifePerRedSocketOnItem, 100)),
                [new(SocketColour.Red)],
                [(Stat.BaseMaximumLife, 100)]
            ),
            (
                "ThePariahBlue",
                "Unset Ring",
                MakeMod(FindModWithStats(Stat.BaseMaximumEnergyShieldPerBlueSocketOnItem), (Stat.BaseMaximumEnergyShieldPerBlueSocketOnItem, 100)),
                [new(SocketColour.Blue)],
                [(Stat.BaseMaximumEnergyShield, 100)]
            ),
            (
                "ThePariahGreen",
                "Unset Ring",
                MakeMod(FindModWithStats(Stat.BaseMaximumManaPerGreenSocketOnItem), (Stat.BaseMaximumManaPerGreenSocketOnItem, 100)),
                [new(SocketColour.Green)],
                [(Stat.BaseMaximumMana, 100)]
            ),
            (
                "ThePariahWhite",
                "Unset Ring",
                MakeMod(FindModWithStats(Stat.ItemFoundQuantityPlusPctPerWhiteSocketOnItem), (Stat.ItemFoundQuantityPlusPctPerWhiteSocketOnItem, 15)),
                [new(SocketColour.White)],
                [(Stat.BaseItemFoundQuantityPlusPct, 15)]
            ),
            (
                "PrismaticEclipse",
                "Twilight Blade",
                MakeMod(FindModWithStats(Stat.GlobalAttackSpeedPlusPctPerGreenSocketOnItem), (Stat.GlobalAttackSpeedPlusPctPerGreenSocketOnItem, 12)),
                [new(SocketColour.Green), new(SocketColour.Green), new(SocketColour.Red)],
                [(Stat.AttackSpeedPlusPct, 24)]
            ),
            (
                "PrismaticEclipseRedBlueWhite",
                "Twilight Blade",
                MakeMod(FindModWithStats(Stat.GlobalWeaponPhysicalDamagePlusPctPerRedSocketOnItem), (Stat.GlobalWeaponPhysicalDamagePlusPctPerRedSocketOnItem, 30)),
                [new(SocketColour.Red), new(SocketColour.Red), new(SocketColour.White)],
                [(Stat.PhysicalDamagePlusPct, 60)]
            ),
            (
                "PrismaticEclipseMeleeRange",
                "Twilight Blade",
                MakeMod(FindModWithStats(Stat.GlobalMeleeRangePlusPerWhiteSocketOnItem), (Stat.GlobalMeleeRangePlusPerWhiteSocketOnItem, 2)),
                [new(SocketColour.White), new(SocketColour.White)],
                [(Stat.MeleeRangePlus, 4)]
            ),
            (
                "PrismaticEclipseManaLeech",
                "Twilight Blade",
                MakeMod(FindModWithStats(Stat.GlobalManaLeechFromPhysicalAttackDamagePermyriadPerBlueSocketOnItem), (Stat.GlobalManaLeechFromPhysicalAttackDamagePermyriadPerBlueSocketOnItem, 80)),
                [new(SocketColour.Blue), new(SocketColour.Blue)],
                [(Stat.ManaLeechFromPhysicalAttackDamagePermyriad, 160)]
            ),
            (
                "Scaeva",
                "Gladius",
                MakeMod(FindModWithStats(Stat.GlobalCriticalStrikeMulitplierPlusPerGreenSocketOnItem), (Stat.GlobalCriticalStrikeMulitplierPlusPerGreenSocketOnItem, 15)),
                [new(SocketColour.Green), new(SocketColour.Red), new(SocketColour.Blue)],
                [(Stat.BaseCriticalStrikeMultiplierPlus, 15)]
            ),
            (
                "ScaevaAoECrit",
                "Gladius",
                MakeMod(FindModWithStats(Stat.BaseSkillAreaOfEffectPlusPctPerRedSocketOnItem), (Stat.BaseSkillAreaOfEffectPlusPctPerRedSocketOnItem, 10)),
                [new(SocketColour.Red), new(SocketColour.Red)],
                [(Stat.BaseSkillAreaOfEffectPlusPct, 20)]
            ),
            (
                "ScaevaBlue",
                "Gladius",
                MakeMod(FindModWithStats(Stat.GlobalCriticalStrikeChancePlusPctPerBlueSocketOnItem), (Stat.GlobalCriticalStrikeChancePlusPctPerBlueSocketOnItem, 25)),
                [new(SocketColour.Blue), new(SocketColour.Blue), new(SocketColour.Blue)],
                [(Stat.CriticalStrikeChancePlusPct, 75)]
            ),
            (
                "CrownOfTheTyrant",
                "Magistrate Crown",
                MakeMod(
                    FindModWithStats(Stat.LocalGrantsAuraMinimumAddedFireDamagePerRedSocket, Stat.LocalGrantsAuraMaximumAddedFireDamagePerRedSocket),
                    (Stat.LocalGrantsAuraMinimumAddedFireDamagePerRedSocket, 64),
                    (Stat.LocalGrantsAuraMaximumAddedFireDamagePerRedSocket, 96)),
                [new(SocketColour.Red), new(SocketColour.Red), new(SocketColour.Green), new(SocketColour.White)],
                [(Stat.GlobalMinimumAddedFireDamage, 128), (Stat.GlobalMaximumAddedFireDamage, 192)]
            ),
            (
                "CrownOfTheTyrantCold",
                "Magistrate Crown",
                MakeMod(
                    FindModWithStats(Stat.LocalGrantsAuraMinimumAddedColdDamagePerGreenSocket, Stat.LocalGrantsAuraMaximumAddedColdDamagePerGreenSocket),
                    (Stat.LocalGrantsAuraMinimumAddedColdDamagePerGreenSocket, 56),
                    (Stat.LocalGrantsAuraMaximumAddedColdDamagePerGreenSocket, 88)),
                [new(SocketColour.Green), new(SocketColour.Green)],
                [(Stat.GlobalMinimumAddedColdDamage, 112), (Stat.GlobalMaximumAddedColdDamage, 176)]
            ),
            (
                "CrownOfTheTyrantLightning",
                "Magistrate Crown",
                MakeMod(
                    FindModWithStats(Stat.LocalGrantsAuraMinimumAddedLightningDamagePerBlueSocket, Stat.LocalGrantsAuraMaximumAddedLightningDamagePerBlueSocket),
                    (Stat.LocalGrantsAuraMinimumAddedLightningDamagePerBlueSocket, 16),
                    (Stat.LocalGrantsAuraMaximumAddedLightningDamagePerBlueSocket, 144)),
                [new(SocketColour.Blue), new(SocketColour.Blue)],
                [(Stat.GlobalMinimumAddedLightningDamage, 32), (Stat.GlobalMaximumAddedLightningDamage, 288)]
            ),
            (
                "CrownOfTheTyrantChaos",
                "Magistrate Crown",
                MakeMod(
                    FindModWithStats(Stat.LocalGrantsAuraMinimumAddedChaosDamagePerWhiteSocket, Stat.LocalGrantsAuraMaximumAddedChaosDamagePerWhiteSocket),
                    (Stat.LocalGrantsAuraMinimumAddedChaosDamagePerWhiteSocket, 47),
                    (Stat.LocalGrantsAuraMaximumAddedChaosDamagePerWhiteSocket, 61)),
                [new(SocketColour.White), new(SocketColour.White)],
                [(Stat.GlobalMinimumAddedChaosDamage, 94), (Stat.GlobalMaximumAddedChaosDamage, 122)]
            ),
        };

        foreach (var row in socketCases)
        {
            var item = SocketedItem(row.BaseQuery, row.Sockets, row.Mod);
            var sum = ItemModStats.Global([item], Program.Items.Mods, Program.Stats);
            EmptySocketPools.ApplyItemSocketScaling([item], Program.Items.Mods, sum);
            foreach (var (stat, expected) in row.Expected)
                Assert.True(sum.GetValueOrDefault(stat) == expected, $"{row.Label} stat {stat}: expected {expected}, got {sum.GetValueOrDefault(stat)}");
        }

        // 2. Equipped Elder item life & Venarius' Astrolabe 6-unique-influence Elemental Conflux through real player equipment.
        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var inv = Game.ItemsOf(player);
            var astrolabeMod = FindModWithStats(Stat.GainElementalConfluxIf6UniqueInfluenceAmoungEquippedNonAmuletItems);
            var elderLifeMod = FindModWithStats(Stat.MaximumLifePerEquippedElderItem);
            var amulet = ItemCatalog.Create(Program.Items.Find("Amber Amulet")!) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Influences = ItemInfluence.Shaper | ItemInfluence.Elder | ItemInfluence.Crusader | ItemInfluence.Redeemer | ItemInfluence.Hunter | ItemInfluence.Warlord,
                Mods = [MakeMod(astrolabeMod, (Stat.GainElementalConfluxIf6UniqueInfluenceAmoungEquippedNonAmuletItems, 1))],
            };
            var gloves = ItemCatalog.Create(Program.Items.Find("Titan Gauntlets")!) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Influences = ItemInfluence.Elder,
                Mods = [MakeMod(elderLifeMod, (Stat.MaximumLifePerEquippedElderItem, 40))],
            };
            var ringBase = Program.Items.Find("Iron Ring")!;
            var helmBase = Program.Items.Find("Hubris Circlet")!;
            var bodyBase = Program.Items.Find("Triumphant Lamellar")!;
            var bootsBase = Program.Items.Find("Silk Slippers")!;
            var beltBase = Program.Items.Find("Leather Belt")!;

            inv.Put(PlayerInventories.Amulet, new(11, 0, 0, amulet));
            inv.Put(PlayerInventories.Gloves, new(12, 0, 0, gloves));
            inv.Put(PlayerInventories.Helmet, new(13, 0, 0, ItemCatalog.Create(helmBase) with { Influences = ItemInfluence.Shaper }));
            inv.Put(PlayerInventories.BodyArmour, new(14, 0, 0, ItemCatalog.Create(bodyBase) with { Influences = ItemInfluence.Crusader }));
            inv.Put(PlayerInventories.Boots, new(15, 0, 0, ItemCatalog.Create(bootsBase) with { Influences = ItemInfluence.Redeemer }));
            inv.Put(PlayerInventories.Belt, new(16, 0, 0, ItemCatalog.Create(beltBase) with { Influences = ItemInfluence.Hunter }));

            // Only 5 unique influences among non-amulet items -> no Elemental Conflux yet; 2 Elder items -> +80 life.
            player.God = true;
            player.Pools = Game.PoolsFor(player, 80);
            var stats5 = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Assert.Equal(0, stats5.GetValueOrDefault(Stat.VirtualHasElementalConflux));
            Assert.Equal(0, stats5.GetValueOrDefault(Stat.AllDamageCanIgnite));
            Assert.True(Game.StatSourceValues(player).GetValueOrDefault(Stat.BaseMaximumLife) >= 80);

            // Add 6th unique non-amulet influence (Warlord) + minimum endurance charges -> Elemental Conflux unlocks!
            var enduMod = Program.Items.Mods.ById("JunMasterMinimumEnduranceCharges1")!;
            inv.Put(PlayerInventories.Ring1, new(17, 0, 0, ItemCatalog.Create(ringBase) with
            {
                Rarity = ItemRarity.Rare,
                Identified = true,
                Influences = ItemInfluence.Warlord,
                Mods = [MakeMod(enduMod, (Stat.BaseMinimumEnduranceCharges, 3))],
            }));
            player.Pools = Game.PoolsFor(player, 80);
            var stats6 = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Assert.Equal(1, stats6.GetValueOrDefault(Stat.VirtualHasElementalConflux));
            Assert.Equal(1, stats6.GetValueOrDefault(Stat.AllDamageCanChillIgniteShock));
            Assert.Equal(1, stats6.GetValueOrDefault(Stat.AllDamageCanIgnite));
            Assert.Equal(1, stats6.GetValueOrDefault(Stat.AllDamageCanChill));
            Assert.Equal(1, stats6.GetValueOrDefault(Stat.AllDamageCanShock));
            Assert.True(stats6.GetValueOrDefault(Stat.BaseChanceToIgnitePct) >= 100);
            Assert.True(stats6.GetValueOrDefault(Stat.ChanceToShockPct) >= 100);

            // 3. Nearby corpses, Strength/Ward/Endurance/Fortification scaling through CharacterPlayerStatsSnapshot.
            var corpseMoveMod = FindModWithStats(Stat.MovementSpeedPlusPctPerNearbyCorpse);
            var corpseLifeMod = FindModWithStats(Stat.LifeRegenerationPerMinutePerNearbyCorpse);
            var corpsePctMod = FindModWithStats(Stat.LifeRegenerationRatePerMinutePctPerNearbyCorpseUpTo3Pct);
            inv.Change(PlayerInventories.Boots, 15, b => b with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    MakeMod(corpseMoveMod, (Stat.MovementSpeedPlusPctPerNearbyCorpse, 5)),
                    MakeMod(corpseLifeMod, (Stat.LifeRegenerationPerMinutePerNearbyCorpse, 480)),
                    MakeMod(corpsePctMod, (Stat.LifeRegenerationRatePerMinutePctPerNearbyCorpseUpTo3Pct, 15)),
                ],
            });
            Assert.True(TryFindPassiveWithStat(Stat.SkillEffectDurationPlusPctPer10Strength, out ushort strDurNode));
            player.Character.Passives = [strDurNode];
            player.Pools = Game.PoolsFor(player, 80);

            var baseline = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            var zombie = (Game.Monsters ??= new MonsterCatalog()).Find("Metadata/Monsters/Zombies/Zombie")!;
            var pos = player.Walk.Position(clock.At);
            for (uint c = 0; c < 15; c++)
            {
                // 13 nearby corpses within 60 cells, 2 far corpses beyond 60 cells.
                int dx = c < 13 ? 20 : 120;
                player.Area.Monsters[500 + c] = new($"c{c}", new(pos.X + dx, pos.Y, 0), 0, 0, 1000)
                {
                    ObjectId = 500 + c,
                    Hostile = true,
                    Dead = true,
                    Life = 0,
                    Variety = zombie,
                    Level = 70,
                };
            }
            Assert.True(Game.FortificationOf(player).State.GrantExplicitStacks(clock.At, 10, 5));

            // Populate StatSourcesCache so TickCorpsewalker updates nearby corpse count cleanly.
            player.Connection.PlayerSent = true;
            _ = Game.StatSourceValues(player);
            await Game.TickCorpsewalker(player);
            var withCorpses = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Assert.Equal(13 * 5, withCorpses.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) - baseline.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
            Assert.Equal(13 * 480, withCorpses.GetValueOrDefault(Stat.BaseLifeRegenerationRatePerMinute) - baseline.GetValueOrDefault(Stat.BaseLifeRegenerationRatePerMinute));
            // 13 * 15 = 195, capped at 180 (3%/s).
            Assert.Equal(180, withCorpses.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct) - baseline.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct));
            Assert.True(withCorpses.GetValueOrDefault(Stat.SkillEffectDurationPlusPct) >= player.Pools.Strength / 10);

            // Direct checks: Strength duration scaling in DynamicScalingStats, SupportCastOnWardBreak per-skill Ward CDR,
            // and Endurance Bleed DoT Multi in ChargeEffects (Ralakesh + Arn's Anguish).
            var dynamicMap = new PlainStatMap(new Dictionary<uint, int>
            {
                [Stat.Strength] = 250,
                [Stat.SkillEffectDurationPlusPctPer10Strength] = 2,
            });
            DynamicScalingStats.ApplyAttributeAndPoolStats(dynamicMap);
            Assert.Equal(50, dynamicMap.GetValueOrDefault(Stat.SkillEffectDurationPlusPct));

            // SupportCastOnWardBreak: CooldownRecoveryRatePlusPctPer100Ward evaluated per supported skill using player.Pools.Ward
            player.Pools = player.Pools with { Ward = 350 };
            var wardSupportedOwn = new Dictionary<uint, int> { [Stat.CooldownRecoveryRatePlusPctPer100Ward] = 5 };
            var emptyOwn = new Dictionary<uint, int>();
            Assert.Equal(15, Game.WardCooldownRecoveryPct(player, stats6, wardSupportedOwn)); // 350/100 * 5 = 15%
            Assert.Equal(0, Game.WardCooldownRecoveryPct(player, stats6, emptyOwn)); // Does not leak to unsupported skills

            // BleedingDotMultiplierPlusPerEnduranceCharge in ChargeEffects (Ralakesh max charges + Arn's Anguish conversion)
            Assert.True(ChargeEffects.Expands(Stat.BleedingDotMultiplierPlusPerEnduranceCharge));
            var bleedChargeSource = new Dictionary<uint, int> { [Stat.BleedingDotMultiplierPlusPerEnduranceCharge] = 7 };
            var ralakesh = ChargeEffects.Expand(k => bleedChargeSource.GetValueOrDefault(k),
                t => t == ChargeType.Endurance ? 4 : 0);
            Assert.Equal(28, ralakesh.GetValueOrDefault(Stat.BleedingDotMultiplierPlus));
            var arnsAnguish = ChargeEffects.Expand(k => bleedChargeSource.GetValueOrDefault(k),
                t => t == ChargeType.Endurance ? 4 : 0, converted: t => t == ChargeType.Endurance);
            Assert.Equal(0, arnsAnguish.GetValueOrDefault(Stat.BleedingDotMultiplierPlus));
            // 4. Per-curse-on-enemy scaling (Doedre's Scorn via TargetDamage + Vixen's Entrapment via TargetStateModifiers).
            var curseTarget = new SpawnedMonster("cursed", new(pos.X + 10, pos.Y, 0), 0, 0, 2000)
            {
                ObjectId = 901,
                Hostile = true,
                Life = 2000,
                Variety = zombie,
                Level = 70,
            };
            var curseStats = new Dictionary<uint, int>
            {
                [Stat.MinimumAddedChaosDamagePerCurseOnEnemy] = 37,
                [Stat.MaximumAddedChaosDamagePerCurseOnEnemy] = 71,
                [Stat.EnergyShieldLeechFromSpellDamagePermyriadPerCurseOnEnemy] = 20,
            };

            var curseTable = new (int ActiveStep, string Effect, double Until, int ExpectedCount, int ExpectedMinChaos, int ExpectedMaxChaos, int ExpectedEsLeech)[]
            {
                (0, "None", 0, 0, 0, 0, 0),
                (1, "Vulnerability", clock.At + 10, 1, 37, 71, 20),
                (2, "Enfeeble", clock.At + 10, 2, 74, 142, 40),
                (3, "TemporalChains", clock.At + 10, 3, 111, 213, 60),
                (4, "Despair", clock.At - 1, 3, 111, 213, 60), // Expired curse must NOT count
            };
            foreach (var c in curseTable)
            {
                if (c.ActiveStep > 0)
                    curseTarget.Curses.Put(new MonsterCurses.Curse(player.Id, c.Effect, 1, 1, 1, clock.At, c.Until, false, false, new Dictionary<uint, int>()), 5);
                var snap = TargetStateSnapshot.From(curseTarget, clock.At, player.Id);
                Assert.Equal(c.ExpectedCount, snap.CurseCount);
                var spellFx = TargetStateModifiers.Evaluate(in snap, new TargetStateContext(Spell: true), curseStats);
                var attackFx = TargetStateModifiers.Evaluate(in snap, new TargetStateContext(Spell: false, HasWeapon: true), curseStats);
                // Doedre's Scorn added chaos per curse is owned by TargetDamage.ContactDamage (no double-count in TargetStateModifiers).
                Assert.Equal(0, spellFx.AddedBaseChaos.Min);
                var contactChaos = Game.ContactDamage(player, curseTarget, clock.At, curseStats).AilmentTargetFlatDamage?[DamageType.Chaos] ?? default;
                Assert.Equal(c.ExpectedMinChaos, contactChaos.Min);
                Assert.Equal(c.ExpectedMaxChaos, contactChaos.Max);
                Assert.Equal(c.ExpectedEsLeech, spellFx.EnergyShieldLeechFromSpellPermyriad);
                Assert.Equal(0, attackFx.EnergyShieldLeechFromSpellPermyriad);
                Assert.Equal(c.ExpectedEsLeech, TargetStateModifiers.EnergyShieldLeechFromSpellPermyriad(curseTarget, clock.At, curseStats));

                var packet = contactChaos.IsZero ? DamagePacket.Empty : DamagePacket.Of(DamageType.Chaos, contactChaos.Min, contactChaos.Max);
                var hit = PlayerHitDamage.Resolve(spellFx.AddBaseTo(packet, 1.0), k => curseStats.GetValueOrDefault(k), new DamageConversion(), spell: true);
                Assert.Equal(c.ExpectedMinChaos, hit[DamageType.Chaos].Min);
                Assert.Equal(c.ExpectedMaxChaos, hit[DamageType.Chaos].Max);
            }
        }
        finally
        {
            Game.AreaUpdateContext.Value = null;
        }
    }

    static void AssertDynamicScalingHotPathsZeroAllocation()
    {
        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        var zombie = (Game.Monsters ??= new MonsterCatalog()).Find("Metadata/Monsters/Zombies/Zombie")!;
        var pos = player.Walk.Position(clock.At);
        for (uint c = 0; c < 4; c++)
            player.Area.Monsters[700 + c] = new($"zc{c}", new(pos.X + 15, pos.Y, 0), 0, 0, 500)
            {
                ObjectId = 700 + c,
                Hostile = true,
                Dead = true,
                Life = 0,
                Variety = zombie,
                Level = 70,
            };

        var target = new SpawnedMonster("curse-target", new(pos.X + 10, pos.Y, 0), 0, 0, 1000)
        {
            ObjectId = 799,
            Hostile = true,
            Life = 1000,
            Variety = zombie,
            Level = 70,
        };
        target.Curses.Put(new MonsterCurses.Curse(player.Id, "Despair", 1, 1, 1, clock.At, clock.At + 10, false, false, new Dictionary<uint, int>()), 3);
        target.Curses.Put(new MonsterCurses.Curse(player.Id, "Enfeeble", 1, 1, 1, clock.At, clock.At + 10, false, false, new Dictionary<uint, int>()), 3);

        var statsDict = new Dictionary<uint, int>
        {
            [Stat.Strength] = 200,
            [Stat.SkillEffectDurationPlusPctPer10Strength] = 1,
            [Stat.DurationOfAilmentsOnSelfPlusPctPerFortification] = 2,
            [Stat.MovementSpeedPlusPctPerNearbyCorpse] = 5,
            [Stat.LifeRegenerationPerMinutePerNearbyCorpse] = 480,
            [Stat.LifeRegenerationRatePerMinutePctPerNearbyCorpseUpTo3Pct] = 15,
            [Stat.MinimumAddedChaosDamagePerCurseOnEnemy] = 37,
            [Stat.MaximumAddedChaosDamagePerCurseOnEnemy] = 71,
            [Stat.EnergyShieldLeechFromSpellDamagePermyriadPerCurseOnEnemy] = 20,
        };
        var map = new PlainStatMap(new Dictionary<uint, int>(statsDict));
        var ctx = new TargetStateContext(Spell: true);

        // Warmup JIT & pre-populate StatMap keys so dictionary bucket inserts don't occur during measurement.
        DynamicScalingStats.ApplyCorpseStats(player, map, clock.At);
        DynamicScalingStats.ApplyAttributeAndPoolStats(map);
        var warmSnap = TargetStateSnapshot.From(target, clock.At, player.Id);
        var warmFx = TargetStateModifiers.Evaluate(in warmSnap, ctx, statsDict);
        int sink = warmFx.EnergyShieldLeechFromSpellPermyriad + DynamicScalingStats.CountNearbyCorpses(player, clock.At);

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            sink += DynamicScalingStats.CountNearbyCorpses(player, clock.At);
            DynamicScalingStats.ApplyCorpseStats(player, map, clock.At);
            DynamicScalingStats.ApplyAttributeAndPoolStats(map);
            var snap = TargetStateSnapshot.From(target, clock.At, player.Id);
            var fx = TargetStateModifiers.Evaluate(in snap, ctx, statsDict);
            sink += (int)fx.AddedBaseChaos.Min + fx.EnergyShieldLeechFromSpellPermyriad;
        }
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.True(sink > 0);
    }
}
