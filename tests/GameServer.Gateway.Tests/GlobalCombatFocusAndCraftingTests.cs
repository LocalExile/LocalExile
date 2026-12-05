using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modules.Blight;
using GameServer.Modules.Deepwater;
using GameServer.Modules.Game;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class GlobalCombatFocusAndCraftingTests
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

    [Fact]
    public async Task Random_element_conversion_Focus_system_and_Ralakesh_Maven_charge_parity()
    {
        // 1. Random-element physical conversion: unresolved tooltip projection (1/3 each), resolved hit, global & weapon local.
        var unresolvedConv = new DamageConversion().AddPhysicalRandomElementConvert(100);
        var projected = unresolvedConv.Apply(DamagePacket.Of(DamageType.Physical, new(300, 300)));
        Assert.Equal(0, projected[DamageType.Physical].Min);
        Assert.Equal(100, projected[DamageType.Fire].Min, 6);
        Assert.Equal(100, projected[DamageType.Cold].Min, 6);
        Assert.Equal(100, projected[DamageType.Lightning].Min, 6);

        var elements = new HashSet<DamageType>();
        for (int seed = 0; seed < 30; seed++)
        {
            var resolved = unresolvedConv.ResolveRandomElement(new Random(seed));
            var hit = resolved.Apply(DamagePacket.Of(DamageType.Physical, new(300, 300)));
            Assert.Equal(0, hit[DamageType.Physical].Min);
            DamageType chosen = hit[DamageType.Fire].Min > 0 ? DamageType.Fire
                : hit[DamageType.Cold].Min > 0 ? DamageType.Cold : DamageType.Lightning;
            elements.Add(chosen);
            Assert.Equal(300, hit[chosen].Min, 6);
        }
        Assert.Equal(3, elements.Count);

        var globalConv = DamageStats.Conversion(
            new Dictionary<uint, int> { [Stat.BaseConvertPctPhysicalDamageToRandomElement] = 50 },
            Program.Stats, attack: true);
        Assert.Equal(50, globalConv.PhysicalRandomElementConvert);

        var weapon = new SkillCatalog.Unarmed(0, 0, 1000, 100)
        {
            ItemClass = "One Hand Sword",
            LocalSources = new Dictionary<uint, int> { [Stat.LocalPhysicalDamagePctToConvertToARandomElement] = 100 },
        };
        var weaponConv = SupportedAttackDamage.WithWeaponGains(new(), weapon);
        Assert.Equal(100, weaponConv.PhysicalRandomElementConvert);

        // 2. Focus system + 3. Ralakesh x Maven belt charge parity through real Player state.
        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Connection.PlayerSent = true;
        player.God = true;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var inv = Game.ItemsOf(player);
            var helmBase = Program.Items.Find("Iron Hat")!;
            var amuletBase = Program.Items.Find("Amber Amulet")!;
            var shieldBase = Program.Items.Find("Twig Spirit Shield")!;
            var ringBase = Program.Items.Find("Iron Ring")!;
            var bootsBase = Program.Items.Find("Rawhide Boots")!;
            var beltBase = Program.Items.Find("Leather Belt")!;

            var noManaFocus = FindModWithStats(Stat.SkillsCostNoManaWhileFocused);
            var immuneFocus = FindModWithStats(Stat.ImmuneToStatusAilmentsWhileFocused);
            var regenFocus = FindModWithStats(Stat.EvasionRatingPctAsLifeRegenerationPerMinuteDuringFocus);
            var fortFocus = FindModWithStats(Stat.MaxFortificationWhileFocusedPlus1Per5);
            var restoreFocus = FindModWithStats(Stat.RestoreEnergyShieldAndManaWhenYouFocusPct);
            var shockNearFocus = Program.Items.Mods.ById("JunMaster2ShockNearbyEnemiesOnFocus1")!;
            var chillNearFocus = FindModWithStats(Stat.ChillNearbyEnemiesWhenYouFocus);
            var shockSelfFocus = FindModWithStats(Stat.ShockSelfForXMsWhenYouFocus);
            var minionHealFocus = FindModWithStats(Stat.MinionsRecoverPctMaximumLifeWhenYouFocus);

            inv.Put(PlayerInventories.Helmet, new(101, 0, 0, ItemCatalog.Create(helmBase) with
            {
                Rarity = ItemRarity.Rare,
                Identified = true,
                Mods = [MakeMod(noManaFocus, (Stat.SkillsCostNoManaWhileFocused, 1))],
            }));
            inv.Put(PlayerInventories.Amulet, new(102, 0, 0, ItemCatalog.Create(amuletBase) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    MakeMod(immuneFocus, (Stat.ImmuneToStatusAilmentsWhileFocused, 1)),
                    MakeMod(regenFocus, (Stat.EvasionRatingPctAsLifeRegenerationPerMinuteDuringFocus, 60)),
                    MakeMod(fortFocus, (Stat.MaxFortificationWhileFocusedPlus1Per5, 25)),
                ],
            }));
            inv.Put(PlayerInventories.Offhand1, new(103, 0, 0, ItemCatalog.Create(shieldBase) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    MakeMod(restoreFocus, (Stat.RestoreEnergyShieldAndManaWhenYouFocusPct, 50)),
                    shockNearFocus.Roll(ModSection.Explicit, new Random(1)),
                    MakeMod(chillNearFocus, (Stat.ChillNearbyEnemiesWhenYouFocus, 1)),
                ],
            }));
            inv.Put(PlayerInventories.Ring1, new(104, 0, 0, ItemCatalog.Create(ringBase) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    MakeMod(shockSelfFocus, (Stat.ShockSelfForXMsWhenYouFocus, 4000)),
                    MakeMod(minionHealFocus, (Stat.MinionsRecoverPctMaximumLifeWhenYouFocus, 50)),
                ],
            }));

            // Ralakesh's Impatience + Arn's Anguish (Endurance converted to Brutal, while CountAsMaxEndurance still active).
            var countMaxEndu = FindModWithStats(ChargeScaling.CountAsMaximumStat(ChargeType.Endurance));
            var enduToBrutal = FindModWithStats(Stat.GainBrutalChargesInsteadOfEnduranceCharges);
            var enduMeleeDamage = FindModWithStats(Stat.MeleeDamagePlusPctPerEnduranceCharge);
            inv.Put(PlayerInventories.Boots, new(105, 0, 0, ItemCatalog.Create(bootsBase) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods = [MakeMod(countMaxEndu, (ChargeScaling.CountAsMaximumStat(ChargeType.Endurance), 1))],
            }));
            inv.Put(PlayerInventories.Belt, new(106, 0, 0, ItemCatalog.Create(beltBase) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods = [MakeMod(enduToBrutal, (Stat.GainBrutalChargesInsteadOfEnduranceCharges, 1))],
            }));
            inv.Put(PlayerInventories.Ring2, new(107, 0, 0, ItemCatalog.Create(ringBase) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods = [MakeMod(enduMeleeDamage, (Stat.MeleeDamagePlusPctPerEnduranceCharge, 5))],
            }));

            var directExpanded = ChargeEffects.Expand(
                k => k == Stat.BleedingDotMultiplierPlusPerEnduranceCharge ? 7
                    : k == Stat.ChanceToDealTripleDamagePctPerBrutalCharge ? 3 : 0,
                t => t == ChargeType.Endurance ? 1 : 0,
                converted: t => t == ChargeType.Endurance,
                rules: null,
                maximum: t => t == ChargeType.Endurance ? 4 : 3,
                includePhysicalReduction: true,
                countsAsMax: t => t == ChargeType.Endurance);
            Assert.Equal(28, directExpanded.GetValueOrDefault(Stat.BleedingDotMultiplierPlus));
            Assert.Equal(3, directExpanded.GetValueOrDefault(Stat.BaseChanceToDealTripleDamagePct));

            player.Pools = Game.PoolsFor(player, 80);
            Assert.False(Game.FocusActive(player));
            var beforeFocus = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Assert.Equal(0, beforeFocus.GetValueOrDefault(Stat.HasFocus));
            Assert.Equal(0, beforeFocus.GetValueOrDefault(Stat.NoManaCost));
            Assert.Equal(0, beforeFocus.GetValueOrDefault(Stat.ImmuneToElementalAilments));
            Assert.Equal(0, beforeFocus.GetValueOrDefault(Stat.ImmuneToBleeding));
            Assert.Equal(0, beforeFocus.GetValueOrDefault(Stat.ImmuneToPoison));
            Assert.True(beforeFocus.GetValueOrDefault(Stat.MeleeDamagePlusPct) >= 3 * 5);
            Assert.Equal(3, Game.StandardChargeCount(player, ChargeType.Endurance));

            var zombie = (Game.Monsters ??= new MonsterCatalog()).Find("Metadata/Monsters/Zombies/Zombie")!;
            var pos = player.Walk.Position(clock.At);
            var nearbyEnemy = new SpawnedMonster("focus-victim", new(pos.X + 15, pos.Y, 0), 0, 0, 2000)
            {
                ObjectId = 810,
                Hostile = true,
                Life = 2000,
                Variety = zombie,
                Level = 70,
            };
            player.Area.Monsters[nearbyEnemy.ObjectId] = nearbyEnemy;

            var focusSkill = Game.GemSkillEffects(player)
                .First(g => Game.SkillsFor(player).EffectId(g.Effect) == "Focus");
            player.PlayerMana = 10;
            await Game.UseInstantSkill(player, focusSkill.Id, 0, pos);
            Assert.True(Game.FocusActive(player));
            player.Area.Step(1, clock.At); // Area stat buffs apply on the area's next frame.

            var duringFocus = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Assert.Equal(1, duringFocus.GetValueOrDefault(Stat.HasFocus));
            Assert.Equal(1, duringFocus.GetValueOrDefault(Stat.NoManaCost));
            Assert.Equal(1, duringFocus.GetValueOrDefault(Stat.ImmuneToElementalAilments));
            Assert.Equal(1, duringFocus.GetValueOrDefault(Stat.ImmuneToBleeding));
            Assert.Equal(1, duringFocus.GetValueOrDefault(Stat.ImmuneToPoison));
            Game.FortificationOf(player).Observe(clock.At, k => duringFocus.GetValueOrDefault(k));
            Assert.Equal(5, Game.FortificationOf(player).AddedMaximum);
            Assert.True(player.PlayerMana > 10);
            Assert.True(nearbyEnemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, clock.At) > 0);
            Assert.True(nearbyEnemy.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, clock.At) > 0);

            clock.At += 5.0;
            await Game.TickInstantBuffSkills(player, clock.At);
            Assert.False(Game.FocusActive(player));
            player.Area.Step(2, clock.At); // The removed buff leaves the area's stats on its next frame.
            var afterFocus = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Assert.Equal(0, afterFocus.GetValueOrDefault(Stat.HasFocus));
            Assert.Equal(0, afterFocus.GetValueOrDefault(Stat.NoManaCost));
        }
        finally
        {
            Game.AreaUpdateContext.Value = default;
        }
    }

    [Fact]
    public void Foulborn_jewels_unique_roll_group_sections_and_corrupted_crafting()
    {
        var items = Program.Items;
        var mods = items.Mods;
        var uniques = Game.Uniques;
        var rolls = Program.Rolls;

        // 1. Remaining Foulborn jewel modifiers: RadiusJewelCatalogue + per-element extra rolls + double armour on suppression.
        var jewelBase = items.Find("Crimson Jewel")!;
        var rng = new Random(1);
        var fireChaosConv = RadiusJewelCatalogue.ReadConversion(
            ItemCatalog.Create(jewelBase) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    FindModWithStats(Stat.LocalUniqueJewelFireResistanceAlsoGrantsFireDamageToConvertToChaosPct).Roll(ModSection.Explicit, rng),
                    FindModWithStats(Stat.LocalJewelAllocatedNotablePassivesInRadiusGrantNothing).Roll(ModSection.Explicit, rng),
                    FindModWithStats(Stat.LocalJewelCopyStatsFromUnallocatedNotablePassivesInRadius).Roll(ModSection.Explicit, rng),
                    FindModWithStats(Stat.LocalUniqueJewelEvasionIncreasesAppliesToArmour).Roll(ModSection.Explicit, rng),
                ],
            }, mods);
        Assert.NotNull(fireChaosConv);
        Assert.NotNull(fireChaosConv.Resistance);
        Assert.Equal(Stat.FireDamagePctToConvertToChaos, fireChaosConv.Resistance!.Target);
        Assert.True(fireChaosConv.SuppressAllocatedNotables);
        Assert.True(fireChaosConv.CopyUnallocatedNotables);
        Assert.Contains(fireChaosConv.Moves, m => m.From == Stat.EvasionRatingPlusPct && m.To == Stat.PhysicalDamageReductionRatingPlusPct);

        var luckyMods = HitRollModifiers.From(stat => stat switch
        {
            Stat.ExtraDamageRollsWithFireDamageIfHaveBlockedAttackRecently => 2,
            Stat.ExtraDamageRollsWithColdDamageIfHaveSuppressedSpellDamageRecently => 1,
            Stat.ExtraDamageRollsWithLightningDamageIfHaveBlockedSpellRecently => 3,
            _ => 0,
        });
        Assert.Equal(2, luckyMods.FireExtraRolls);
        Assert.Equal(1, luckyMods.ColdExtraRolls);
        Assert.Equal(3, luckyMods.LightningExtraRolls);

        var mixedHit = DamagePacket.Of(DamageType.Fire, new(10, 100))
            .Add(DamagePacket.Of(DamageType.Physical, new(10, 100)));
        var luckyRoll = luckyMods.RollOutgoingHit(mixedHit, new Random(7));
        Assert.InRange(luckyRoll[DamageType.Fire].Min, 10, 100);

        var clock = new TestClock();
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var inv = Game.ItemsOf(player);
            var armourSuppressStat = FindModWithStats(Stat.SpellSuppressionChanceModifiersApplyToChanceToDoubleArmourEffectOnHitAtPctValue);
            var suppressMod = FindModWithStats(Stat.BaseSpellSuppressionChancePct);
            inv.Put(PlayerInventories.Ring1, new(201, 0, 0, ItemCatalog.Create(items.Find("Iron Ring")!) with
            {
                Rarity = ItemRarity.Unique,
                Identified = true,
                Mods =
                [
                    MakeMod(armourSuppressStat, (Stat.SpellSuppressionChanceModifiersApplyToChanceToDoubleArmourEffectOnHitAtPctValue, 50)),
                    MakeMod(suppressMod, (Stat.BaseSpellSuppressionChancePct, 80)),
                ],
            }));
            player.Pools = Game.PoolsFor(player, 80);
            var stats = Game.CharacterPlayerStatsSnapshot(player, out _, out _);
            Assert.True(stats.GetValueOrDefault(RecentEnemyHits.VirtualChance) >= 40);
        }
        finally
        {
            Game.AreaUpdateContext.Value = default;
        }

        // 2. Section-scoped RollGroup: Ralakesh's Impatience (3 explicit variants) & 3.29 Eyes of the Greatwolf (2 Enchant mods).
        var seenRalakesh = new HashSet<string>();
        for (int seed = 0; seed < 40; seed++)
        {
            var ral = uniques.Create("Ralakesh's Impatience", new Random(seed))!;
            var chargeMod = Assert.Single(ral.Mods, m =>
                m.Section == ModSection.Explicit
                && mods.ByHash(m.Hash)!.Id.StartsWith("CountAsHavingMax", StringComparison.Ordinal));
            seenRalakesh.Add(mods.ByHash(chargeMod.Hash)!.Id);
        }
        Assert.Equal(3, seenRalakesh.Count);

        var greatwolfDef = uniques.Find("Eyes of the Greatwolf")!;
        Assert.Null(greatwolfDef.Implicits);
        bool sawScaledEnchant = false;
        for (int seed = 0; seed < 20; seed++)
        {
            var greatwolf = uniques.Create(greatwolfDef, new Random(seed))!;
            var gwEnchants = greatwolf.Mods.Where(m => m.Section == ModSection.Enchant).ToArray();
            Assert.Equal(2, gwEnchants.Length);
            Assert.All(gwEnchants, m => Assert.StartsWith("TalismanEnchant", mods.ByHash(m.Hash)!.Id, StringComparison.Ordinal));
            Assert.NotEqual(gwEnchants[0].Hash, gwEnchants[1].Hash);
            var gwRule = HeistModifierMagnitudes.For(greatwolf, mods);
            Assert.NotNull(gwRule);
            if (gwEnchants.Any(m => gwRule!(m, mods.ByHash(m.Hash)!, 0, 0) is int scaled && scaled != m.Values[0]))
                sawScaledEnchant = true;
        }
        Assert.True(sawScaledEnchant);

        // 3. Global "Can be modified while Corrupted" across ordinary currency, bench, Blight anoints, Deepwater; Vaal/Mirror blocked.
        BlightModule.LoadData();
        var bench = new BenchCrafting(items, rolls, "data");
        var essences = new EssenceCrafting(items, rolls, "data");
        var corruptAllowMod = mods.ById("ModifyableWhileCorruptedUnique__1")!;
        var amuletBase = items.Find("Amber Amulet")!;
        var lifeBenchRecipe = bench.All.First(r => r.Mod is not null && r.Sockets == 0 && r.Links == 0
            && r.Colours.Length == 0 && r.Classes.Contains(amuletBase.ClassRow));
        var amuletEssence = essences.All.First(e => essences.Guaranteed(e, amuletBase) is { Domain: var dom } m
            && dom == amuletBase.ModDomain && m.GenerationType is ItemRolls.Prefix or ItemRolls.Suffix);

        var plainCorrupted = ItemCatalog.Create(amuletBase) with
        {
            Rarity = ItemRarity.Rare,
            Identified = true,
            Corrupted = true,
        };
        var modifiableCorrupted = plainCorrupted with
        {
            Mods = [new(ModSection.Implicit, corruptAllowMod.Hash, [1])],
        };

        Assert.Null(CurrencyEffects.Catalyst(plainCorrupted, amuletBase, 1, mods));
        Assert.NotNull(CurrencyEffects.Catalyst(modifiableCorrupted, amuletBase, 1, mods));
        Assert.NotNull(rolls.Chaos(modifiableCorrupted, new Random(5)));
        Assert.Null(rolls.Chaos(plainCorrupted, new Random(5)));
        Assert.Null(rolls.Mirror(modifiableCorrupted));
        Assert.Null(rolls.Vaal(modifiableCorrupted, amuletBase, items.Requirements(amuletBase), new Random(5)));
        Assert.NotNull(bench.Apply(lifeBenchRecipe.Row, modifiableCorrupted, new Random(5)));
        Assert.Null(bench.Apply(lifeBenchRecipe.Row, plainCorrupted, new Random(5)));
        Assert.Null(essences.Apply(amuletEssence.Hash, plainCorrupted with { Rarity = ItemRarity.Normal }, new Random(5)));
        Assert.NotNull(essences.Apply(amuletEssence.Hash, modifiableCorrupted with { Rarity = ItemRarity.Normal }, new Random(5)));

        var clear = ItemCatalog.Create(items.Find("Clear Oil")!) with { Identified = true };
        Assert.False(BlightAnointing.TryCraft(plainCorrupted, [clear, clear, clear], items, new Random(1), out _, out _));
        Assert.True(BlightAnointing.TryCraft(modifiableCorrupted, [clear, clear, clear], items, new Random(1), out var anointed, out _));
        Assert.Single(ItemAnoints.Read(anointed!, mods));

        var weaponBase = items.Find("Vaal Greatsword")!;
        Assert.NotNull(DeepwaterCrafting.InputItemRefusal(items, ItemCatalog.Create(weaponBase) with { Corrupted = true, Identified = true }));
        Assert.Null(DeepwaterCrafting.InputItemRefusal(items, ItemCatalog.Create(weaponBase) with
        {
            Corrupted = true,
            Identified = true,
            Mods = [new(ModSection.Implicit, corruptAllowMod.Hash, [1])],
        }));

        // Influenced Exalted Orbs: a rare with no influence gets the orb's influence and one mod of that influence's pool.
        var armourBase = items.Find("Metadata/Items/Armours/BodyArmours/BodyStr1")!;
        string hunterTag = Assert.Single(rolls.TagsWith(armourBase, ItemInfluence.Hunter).Except(armourBase.Tags));
        var rolled = rolls.Roll(ItemCatalog.Create(armourBase) with { ItemLevel = 82, Identified = true }, ItemRarity.Rare, new Random(3));
        var plainRare = rolled with { Mods = [.. rolled.Mods.Where(m => m.Section == ModSection.Explicit).Take(2)] };
        Assert.False(rolls.HasAffixSpawnedBy(plainRare, hunterTag));
        var exalted = InfluencedItems.Exalt(items, rolls, plainRare, ItemInfluence.Hunter, new Random(4));
        Assert.NotNull(exalted);
        Assert.Equal(ItemInfluence.Hunter, exalted!.Influences);
        Assert.Equal(3, exalted.Mods.Count(m => m.Section == ModSection.Explicit));
        Assert.True(rolls.HasAffixSpawnedBy(exalted, hunterTag));
        // Refused: any influence already (the same one too), not rare, fractured, synthesised, corrupted, below the pool.
        foreach (var refused in new[]
        {
            plainRare with { Influences = ItemInfluence.Shaper }, plainRare with { Influences = ItemInfluence.Hunter },
            plainRare with { Rarity = ItemRarity.Magic }, plainRare with { FracturedCount = 1 },
            plainRare with { Synthesised = true }, plainRare with { Corrupted = true }, plainRare with { ItemLevel = 1 },
        })
            Assert.Null(InfluencedItems.Exalt(items, rolls, refused, ItemInfluence.Hunter, new Random(4)));
        // Eldritch Ichors and Embers refuse influenced armour.
        Assert.NotNull(rolls.EldritchIchor(plainRare, armourBase, 1, new Random(5)));
        Assert.Null(rolls.EldritchIchor(exalted, armourBase, 1, new Random(5)));
        Assert.Null(rolls.EldritchEmber(exalted, armourBase, 1, new Random(5)));
        // A dropped influenced rare without an influenced affix gets one; one that has it is unchanged.
        var droppedHunter = plainRare with { Influences = ItemInfluence.Hunter };
        Assert.True(rolls.HasAffixSpawnedBy(InfluencedItems.WithInfluencedAffix(rolls, armourBase, droppedHunter, new Random(6)), hunterTag));
        Assert.Same(exalted, InfluencedItems.WithInfluencedAffix(rolls, armourBase, exalted, new Random(6)));
    }
}
