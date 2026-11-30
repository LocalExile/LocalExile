using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class StatEngineL1GemWeaponTests
{
    static Item Gem(string name, int level = 20)
    {
        var type = Program.Items.FindGem(name)!.Value;
        return ItemCatalog.Create(type.Type) with
        {
            GemVariant = type.Variant.Index,
            GemExperience = Program.Items.Gem(type.Type)!.ExperienceFor(level),
        };
    }

    static Item SocketedSword(params Item[] gems)
    {
        var sword = ItemCatalog.Create(Program.Items.Find(
            "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword1")!);
        return sword with
        {
            Sockets = [.. gems.Select(g => new ItemSocket(SocketColour.White, g))],
            Links = gems.Length > 0 ? [(byte)gems.Length] : null,
        };
    }

    static void ReplaceSlot(PlayerInventories items, byte row, Item item)
    {
        foreach (var existing in items.Items(row).ToArray()) items.Remove(row, existing.Id);
        items.Add(row, 0, 0, item);
    }

    [Fact]
    public void Spell_element_gem_levels_and_replica_dragonfangs_flight_raise_matching_active_gems_only()
    {
        using var f = new AnimatedAdmissionTests.Fixture();
        var player = f.Player;
        var items = Game.ItemsOf(player);
        foreach (var existing in items.Items(PlayerInventories.Weapon1).ToArray())
            items.Remove(PlayerInventories.Weapon1, existing.Id);

        var overrides = new Dictionary<uint, int>();
        using var hook = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (!ReferenceEquals(owner, player)) return values;
            foreach (var (k, v) in overrides) values[k] = v;
            return values;
        });

        // 1. All 5 <element>_spell_skill_gem_level_+ stats raise matching spell gems and leave element-matched attacks & supports unchanged.
        (uint Stat, string SpellGem, string NonSpellAttackGem)[] spellElementCases =
        [
            (Stat.PhysicalSpellSkillGemLevelPlus, "Blade Vortex", "Double Strike"),
            (Stat.FireSpellSkillGemLevelPlus, "Fireball", "Molten Strike"),
            (Stat.ColdSpellSkillGemLevelPlus, "Freezing Pulse", "Frost Blades"),
            (Stat.LightningSpellSkillGemLevelPlus, "Arc", "Lightning Strike"),
            (Stat.ChaosSpellSkillGemLevelPlus, "Essence Drain", "Viper Strike"),
        ];

        Item supportGem = Gem("Added Fire Damage Support");
        Item chaosSpellSupport = Gem("Impending Doom Support");
        Item lightningSpellSupport = Gem("Archmage Support");
        foreach (var (stat, spellName, attackName) in spellElementCases)
        {
            overrides.Clear();
            Item spellGem = Gem(spellName);
            Item attackGem = Gem(attackName);
            ReplaceSlot(items, PlayerInventories.Weapon1, SocketedSword(spellGem, attackGem, supportGem));

            Assert.Equal(20, Game.EffectiveGemLevel(player, spellGem, 0));
            Assert.Equal(20, Game.EffectiveGemLevel(player, attackGem, 0));
            Assert.Equal(20, Game.EffectiveGemLevel(player, supportGem, 0));
            Assert.Equal(20, Game.EffectiveGemLevel(player, chaosSpellSupport, 0));
            Assert.Equal(20, Game.EffectiveGemLevel(player, lightningSpellSupport, 0));

            overrides[stat] = 3;
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);
            Assert.Equal(23, Game.EffectiveGemLevel(player, spellGem, 0));
            Assert.Equal(20, Game.EffectiveGemLevel(player, attackGem, 0));
            Assert.Equal(20, Game.EffectiveGemLevel(player, supportGem, 0));
            Assert.Equal(20, Game.EffectiveGemLevel(player, chaosSpellSupport, 0));
            Assert.Equal(20, Game.EffectiveGemLevel(player, lightningSpellSupport, 0));
        }

        // Preserve melee_skill_gem_level_+ alongside all 5 elemental spell gem-level stats.
        overrides.Clear();
        Item meleeGem = Gem("Double Strike");
        Item spellGemCheck = Gem("Fireball");
        ReplaceSlot(items, PlayerInventories.Weapon1, SocketedSword(meleeGem, spellGemCheck));
        overrides[Stat.MeleeSkillGemLevelPlus] = 2;
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Assert.Equal(22, Game.EffectiveGemLevel(player, meleeGem, 0));
        Assert.Equal(20, Game.EffectiveGemLevel(player, spellGemCheck, 0));

        // Real unique integration: Cold Iron Point (+3 physical spell gems), active weapon set only.
        overrides.Clear();
        var uniqueCatalog = new UniqueCatalog(Program.Items);
        var coldIronDef = Assert.IsType<UniqueCatalog.Definition>(uniqueCatalog.Find("Cold Iron Point"));
        Item coldIronPoint = Assert.IsType<Item>(uniqueCatalog.Create(coldIronDef, new Random(1)));
        Item bladeVortex = Gem("Blade Vortex");
        Item doubleStrike = Gem("Double Strike");
        ReplaceSlot(items, PlayerInventories.Weapon1, coldIronPoint with
        {
            Sockets = [new(SocketColour.Green, bladeVortex), new(SocketColour.Green, doubleStrike)],
            Links = [2],
        });
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Assert.Equal(23, Game.EffectiveGemLevel(player, bladeVortex, 0));
        Assert.Equal(20, Game.EffectiveGemLevel(player, doubleStrike, 0));
        // Inactive weapon set (Weapon2) must not grant weapon global gem-level bonuses.
        ReplaceSlot(items, PlayerInventories.Weapon1, SocketedSword(bladeVortex, doubleStrike));
        ReplaceSlot(items, PlayerInventories.Weapon2, coldIronPoint);
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        Assert.Equal(20, Game.EffectiveGemLevel(player, bladeVortex, 0));
        foreach (var existing in items.Items(PlayerInventories.Weapon2).ToArray())
            items.Remove(PlayerInventories.Weapon2, existing.Id);

        // 2. Replica Dragonfang's Flight: +3 to matching skill gem (base, Vaal, transfigured) and +0 to non-matching/support gems.
        ReplaceSlot(items, PlayerInventories.Weapon1, SocketedSword(Gem("Fireball")));
        var dragonfangDef = Assert.IsType<UniqueCatalog.Definition>(uniqueCatalog.Find("Replica Dragonfang's Flight"));
        Item dragonfang = Assert.IsType<Item>(uniqueCatalog.Create(dragonfangDef, new Random(7)));
        uint randomSkillHash = Program.Items.Mods.ById("RandomSkillUnique__1")!.Hash;

        // Index 1 = Fireball (base + Vaal Fireball); Index 2 = Ice Nova (base + Vaal Ice Nova + Ice Nova of Frostbolts).
        (int Index, string[] Matching, string[] NonMatching)[] dragonfangCases =
        [
            (1, ["Fireball", "Vaal Fireball"], ["Ice Nova", "Molten Strike", "Added Fire Damage Support"]),
            (2, ["Ice Nova", "Vaal Ice Nova", "Ice Nova of Frostbolts"], ["Fireball", "Vaal Fireball", "Added Fire Damage Support"]),
        ];

        foreach (var (index, matching, nonMatching) in dragonfangCases)
        {
            Item amulet = dragonfang with
            {
                Mods = [.. dragonfang.Mods.Select(m => m.Hash == randomSkillHash ? m with { Values = [3, index] } : m)],
            };
            ReplaceSlot(items, PlayerInventories.Amulet, amulet);
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);

            foreach (string name in matching)
                Assert.Equal(23, Game.EffectiveGemLevel(player, Gem(name), 0));
            foreach (string name in nonMatching)
                Assert.Equal(20, Game.EffectiveGemLevel(player, Gem(name), 0));
        }
    }

    [Fact]
    public void Bow_added_attack_damage_and_weapon_global_damage_scale_only_valid_contexts()
    {
        using var f = new AnimatedAdmissionTests.Fixture();
        var player = f.Player;
        var items = Game.ItemsOf(player);
        foreach (var existing in items.Items(PlayerInventories.Weapon1).ToArray())
            items.Remove(PlayerInventories.Weapon1, existing.Id);

        Item crudeBow = ItemCatalog.Create(Program.Items.Find("Crude Bow")!);
        Item shortSword = ItemCatalog.Create(Program.Items.Find("Rusted Sword")!);
        Item driftwoodWand = ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!);

        ReplaceSlot(items, PlayerInventories.Weapon1, crudeBow);
        var bowWeapon = Game.WeaponFor(player);
        ReplaceSlot(items, PlayerInventories.Weapon1, shortSword);
        var swordWeapon = Game.WeaponFor(player);
        ReplaceSlot(items, PlayerInventories.Weapon1, driftwoodWand);
        var wandWeapon = Game.WeaponFor(player);

        // 1. All 10 bow added attack damage stats apply ONLY when attacking with a bow.
        (DamageType Type, uint MinStat, uint MaxStat, int Min, int Max)[] bowDamageCases =
        [
            (DamageType.Physical, Stat.AttackMinimumAddedPhysicalDamageWithBow, Stat.AttackMaximumAddedPhysicalDamageWithBow, 11, 22),
            (DamageType.Fire, Stat.AttackMinimumAddedFireDamageWithBow, Stat.AttackMaximumAddedFireDamageWithBow, 13, 27),
            (DamageType.Cold, Stat.AttackMinimumAddedColdDamageWithBows, Stat.AttackMaximumAddedColdDamageWithBows, 17, 31),
            (DamageType.Lightning, Stat.AttackMinimumAddedLightningDamageWithBows, Stat.AttackMaximumAddedLightningDamageWithBows, 19, 43),
            (DamageType.Chaos, Stat.AttackMinimumAddedChaosDamageWithBows, Stat.AttackMaximumAddedChaosDamageWithBows, 23, 41),
        ];

        var zeroStats = new Dictionary<uint, int>();
        var bowBase = SupportedAttackDamage.Raw(bowWeapon, zeroStats.GetValueOrDefault, new(0));
        var swordBase = SupportedAttackDamage.Raw(swordWeapon, zeroStats.GetValueOrDefault, new(0), melee: true);
        var wandBase = SupportedAttackDamage.Raw(wandWeapon, zeroStats.GetValueOrDefault, new(0));

        foreach (var (type, minStat, maxStat, min, max) in bowDamageCases)
        {
            var stats = new Dictionary<uint, int> { [minStat] = min, [maxStat] = max };
            int Get(uint k) => stats.GetValueOrDefault(k);

            var bowRaw = SupportedAttackDamage.Raw(bowWeapon, Get, new(0));
            Assert.Equal(new DamageRange(bowBase[type].Min + min, bowBase[type].Max + max), bowRaw[type]);

            var bowHit = AttackSkillHit.Resolve(bowWeapon, stats, [], Program.Stats, new(0), 10_000, projectile: true);
            Assert.Equal(new DamageRange(bowBase[type].Min + min, bowBase[type].Max + max), bowHit[type]);

            // Sword, wand, and spell hits remain unaffected.
            Assert.Equal(swordBase[type], SupportedAttackDamage.Raw(swordWeapon, Get, new(0), melee: true)[type]);
            Assert.Equal(wandBase[type], SupportedAttackDamage.Raw(wandWeapon, Get, new(0))[type]);
            Assert.Equal(new DamageRange(0, 0), DamageStats.RawAdded(DamagePacket.Empty, Get, spell: true)[type]);
        }

        // Real equipped item with bow added cold damage (Hyrri's Ire) -> scales Bow attack, not Sword/Wand.
        var uniqueCatalog = new UniqueCatalog(Program.Items);
        var hyrriDef = Assert.IsType<UniqueCatalog.Definition>(uniqueCatalog.Find("Hyrri's Ire"));
        Item hyrriBody = Assert.IsType<Item>(uniqueCatalog.Create(hyrriDef, new Random(3)));
        ReplaceSlot(items, PlayerInventories.BodyArmour, hyrriBody);
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        var playerWithHyrri = Game.CharacterPlayerStats(player);
        int hyrriMin = playerWithHyrri[Stat.AttackMinimumAddedColdDamageWithBows];
        int hyrriMax = playerWithHyrri[Stat.AttackMaximumAddedColdDamageWithBows];
        Assert.True(hyrriMin > 0 && hyrriMax >= hyrriMin);

        ReplaceSlot(items, PlayerInventories.Weapon1, crudeBow);
        var bowHitWithHyrri = Game.AttackHit(Game.WeaponFor(player), playerWithHyrri, melee: false, accuracy: new(0));
        Assert.Equal(hyrriMin, bowHitWithHyrri[DamageType.Cold].Min, 6);
        Assert.Equal(hyrriMax, bowHitWithHyrri[DamageType.Cold].Max, 6);

        ReplaceSlot(items, PlayerInventories.Weapon1, driftwoodWand);
        var wandHitWithHyrri = Game.AttackHit(Game.WeaponFor(player), playerWithHyrri, melee: false, accuracy: new(0));
        Assert.Equal(0, wandHitWithHyrri[DamageType.Cold].Max, 6);
        foreach (var existing in items.Items(PlayerInventories.BodyArmour).ToArray())
            items.Remove(PlayerInventories.BodyArmour, existing.Id);

        // 2. on_weapon_global_damage_+%: scales attacks, spells, and DoT/ailments without double-counting, and SpellIncrease stays spell-only.
        var globalStats = new Dictionary<uint, int>
        {
            [Stat.OnWeaponGlobalDamagePlusPct] = 150,
            [Stat.DamagePlusPct] = 50,
            [Stat.SpellDamagePlusPct] = 20,
        };
        int GlobalGet(uint k) => globalStats.GetValueOrDefault(k);

        // Total global = 50 + 150 = 200%; SpellIncrease stays 20% (not polluted by global damage).
        Assert.Equal(200, DamageStats.GlobalDamageIncrease(GlobalGet), 9);
        Assert.Equal(20, DamageStats.SpellIncrease(GlobalGet), 9);
        Assert.Equal(200, DamageStats.AttackIncrease(GlobalGet, DamageType.Physical, melee: true), 9);

        var attackHit = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Physical, 100, 100), GlobalGet, new(), spell: false, melee: true);
        Assert.Equal(300, attackHit[DamageType.Physical].Min, 6); // 100 * (1 + 2.00)

        var spellHit = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Fire, 100, 100), GlobalGet, new(), spell: true);
        Assert.Equal(320, spellHit[DamageType.Fire].Min, 6); // 100 * (1 + 2.00 + 0.20)

        var ailmentRows = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: true),
            DamagePacket.Of(DamageType.Fire, 100, 100), new(), GlobalGet).ToDictionary(r => r.Stat, r => r.Value);
        // Ignite base = 90/sec * 60 = 5400/min, scaled by 1 + 2.00 = 3.0 -> 16200.
        Assert.Equal(16200, ailmentRows[Stat.MinimumIgniteDamageToDealPerMinuteFromNonCriticalMainHandDamage]);

        // Real equipped unique: The Grey Spire (300-400% on_weapon_global_damage_+%, IsLocal=0).
        var greySpireDef = Assert.IsType<UniqueCatalog.Definition>(uniqueCatalog.Find("The Grey Spire"));
        Item greySpire = Assert.IsType<Item>(uniqueCatalog.Create(greySpireDef, new Random(11)));
        ReplaceSlot(items, PlayerInventories.Weapon1, greySpire);
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        var spireStats = Game.CharacterPlayerStats(player);
        int spirePct = spireStats[Stat.OnWeaponGlobalDamagePlusPct];
        Assert.InRange(spirePct, 300, 400);
        // Must NOT also fold on_weapon_global_damage_+% into damage_+%, or DamageStats.GlobalDamageIncrease would double-count it.
        Assert.Equal(0, spireStats.GetValueOrDefault(Stat.DamagePlusPct));
        Assert.Equal(spirePct, DamageStats.GlobalDamageIncrease(spireStats.GetValueOrDefault), 9);

        var spireWeapon = Game.WeaponFor(player);
        var baselineAttack = Game.AttackHit(spireWeapon, zeroStats, melee: true, accuracy: new(0));
        var scaledAttack = Game.AttackHit(spireWeapon, spireStats, melee: true, accuracy: new(0));
        double expectedScale = 1 + spirePct / 100.0;
        Assert.Equal(baselineAttack[DamageType.Physical].Min * expectedScale, scaledAttack[DamageType.Physical].Min, 4);

        var spireSpell = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Fire, 100, 100), spireStats.GetValueOrDefault, new(), spell: true);
        Assert.Equal(100 * expectedScale, spireSpell[DamageType.Fire].Min, 4);

        var spireAilments = AilmentPanelStats.Compute(new("main_hand", Spell: false, Melee: true),
            DamagePacket.Of(DamageType.Fire, 100, 100), new(), spireStats.GetValueOrDefault).ToDictionary(r => r.Stat, r => r.Value);
        Assert.Equal((int)Math.Round(5400 * expectedScale), spireAilments[Stat.MinimumIgniteDamageToDealPerMinuteFromNonCriticalMainHandDamage]);

        // Inactive weapon set (Weapon2) must not grant on_weapon_global_damage_+%.
        ReplaceSlot(items, PlayerInventories.Weapon1, shortSword);
        ReplaceSlot(items, PlayerInventories.Weapon2, greySpire);
        Game.MarkPlayerStats(player, PlayerStatStep.Sources);
        var swappedStats = Game.CharacterPlayerStats(player);
        Assert.Equal(0, swappedStats.GetValueOrDefault(Stat.OnWeaponGlobalDamagePlusPct));
        var unscaledSpell = PlayerHitDamage.Resolve(DamagePacket.Of(DamageType.Fire, 100, 100), swappedStats.GetValueOrDefault, new(), spell: true);
        Assert.Equal(100, unscaledSpell[DamageType.Fire].Min, 4);
    }
}
