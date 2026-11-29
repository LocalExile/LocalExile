using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using League = GameServer.Core.Accounts.League;

namespace GameServer.Gateway.Tests;

/// <summary>Generic mod-facing item hooks: Mods-component wire extensions, derived item mods, granted passives,
/// full-item currency use (including corrupted targets and Hinekora foresight), and ContentData stack safety.</summary>
public sealed class ModItemHooksTests
{
    [Fact]
    public void Item_wire_and_extra_mod_hooks_cover_serialization_stats_grants_stacking_and_unload()
    {
        var previousLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        string ownerA = $"test-wire-a-{Guid.NewGuid():N}";
        string ownerB = $"test-wire-b-{Guid.NewGuid():N}";
        string ownerBad = $"test-wire-bad-{Guid.NewGuid():N}";
        string key = $"test.mod.{Guid.NewGuid():N}";
        string dbName = $"mod-item-hooks-{Guid.NewGuid():N}";
        TestEnvironment.OpenOwnSaves(dbName);
        try
        {
            var items = Program.Items;
            var mods = items.Mods;
            var swordType = items.All.First(t => t.Class == "One Hand Sword" && t.Components.Contains("Mods") && t.Implicits is { Count: > 0 });
            var lifeMod = mods.ById("IncreasedLife7")!;
            var explicitEffectMod = mods.All.First(m => m.Stats.Any(s => s.Id == Stat.LocalExplicitModEffectPlusPct));
            var implicitMagMod = mods.All.First(m => m.Stats.Any(s => s.Id == Stat.LocalImplicitStatMagnitudePlusPct));
            var attrReqMod = mods.All.First(m => m.Stats.Any(s => s.Id == Stat.LocalAttributeRequirementsPlusPct));
            var highLevelMod = mods.All.First(m => m.Level >= 80 && m.Stats.Count > 0);
            var grantedSkillMod = mods.All.First(m => m.GrantedEffectLevels.Count > 0
                && m.GrantedEffectLevels.Any(row => Program.Skills.EffectsPerLevel(row) is { } e && !Program.Skills.IsSupportEffect(e.Effect)));
            var supportGrantMod = mods.All.First(m => m.GrantedEffectLevels.Count > 0
                && m.GrantedEffectLevels.Any(row => Program.Skills.EffectsPerLevel(row) is { } e && Program.Skills.IsSupportEffect(e.Effect)));

            ItemMod RollWith(ModCatalog.Mod row, int value) =>
                new(ModSection.Hidden, row.Hash, [.. row.Stats.Select(_ => value)]);

            var derivedMods = new ItemMod[]
            {
                new(ModSection.Hidden, lifeMod.Hash, [75]),
                RollWith(explicitEffectMod, 50),
                RollWith(implicitMagMod, 100),
                RollWith(attrReqMod, 50),
                new(ModSection.Hidden, highLevelMod.Hash, [.. highLevelMod.Stats.Select(s => s.Min)]),
                new(ModSection.Hidden, grantedSkillMod.Hash, [.. grantedSkillMod.Stats.Select(s => s.Min)]),
                new(ModSection.Hidden, supportGrantMod.Hash, [.. supportGrantMod.Stats.Select(s => s.Min)]),
            };

            byte[] beforeRelicBytes = [0xAA, 0xBB, 0xCC, 0xDD, 0x05];
            byte[] afterMagicBytes = [0x11, 0x22, 0x33, 0x44];
            byte[] competingAfterBytes = [0x99, 0x99];

            // Throwing subscriber must be isolated; core flags and empty bit-6/bit-7 flags must never corrupt the stream.
            GameEvents.ItemModsWire.Add(ownerBad, item => item.ContentData?.ContainsKey(key) == true
                ? throw new InvalidOperationException("simulated mod failure") : default);
            GameEvents.ItemModsWire.Add(ownerA, item => item.ContentData?.GetValueOrDefault(key) switch
            {
                "full" => new(ExtraFlags: 0x0008 | 0x0002 | 0x0400, BeforeRelic: beforeRelicBytes, AfterMagicProperties: afterMagicBytes),
                "empty-flags" => new(ExtraFlags: 0x0040 | 0x0080 | 0x0002),
                _ => default,
            });
            GameEvents.ItemModsWire.Add(ownerB, item => item.ContentData?.GetValueOrDefault(key) == "full"
                ? new(AfterMagicProperties: competingAfterBytes) : default);
            GameEvents.ItemExtraMods.Add(ownerA, item => item.ContentData?.GetValueOrDefault(key) == "full" ? derivedMods : null);

            // 1. Mods-component wire layout: bits 3/6/7, core flag masking, empty-payload guard, first-winner slot merge.
            var wireItem = new Item(1, ["Mods"], 1)
            {
                ItemLevel = 84,
                RelicStyle = 9,
                MemoryStrands = 27,
                Intangibility = 74,
                ContentData = new Dictionary<string, string> { [key] = "full" },
            };
            byte[] frame = wireItem.Payload();
            // Header: u32 typeHash (4) + u16 headerFlags (2) + u8 ilvl (1) + u8 reqLvl (1) + u16 modsFlags (2) = 10.
            ushort modsFlags = (ushort)(frame[8] | (frame[9] << 8));
            Assert.Equal((ushort)(0x0010 | 0x0008 | 0x0040 | 0x0080), modsFlags); // Relic | bit3 | bit6 | bit7; Mirrored/Vestigial masked off.
            Assert.Equal(beforeRelicBytes, frame[10..15]);
            Assert.Equal((byte)9, frame[15]); // RelicStyle comes after bit-6 bytes.
            Assert.Equal(afterMagicBytes, frame[^6..^2]); // Bit-7 bytes come after MagicProperties and before trailing bytes; ownerA wins over ownerB.
            Assert.Equal(new byte[] { 27, 74 }, frame[^2..]);

            // Empty bit-6/bit-7 payloads must strip bits 6 and 7 so the client never desyncs.
            var guarded = wireItem with { RelicStyle = null, ContentData = new Dictionary<string, string> { [key] = "empty-flags" } };
            byte[] guardedFrame = guarded.Payload();
            Assert.Equal((ushort)0, (ushort)(guardedFrame[8] | (guardedFrame[9] << 8)));

            // 2. ContentData persists cleanly via SaveRows without writing derived extra mods into item_mods, and invalidates RequiredLevel.
            var sword = ItemCatalog.Create(swordType) with
            {
                Rarity = ItemRarity.Rare,
                Mods = [.. ItemCatalog.Create(swordType).Mods, new(ModSection.Explicit, lifeMod.Hash, [100])],
                ContentData = new Dictionary<string, string> { [key] = "full" },
                RequiredLevel = 12,
            };
            CharacterSaves.Write("ModHookSave", new(new() { [PlayerInventories.MainInventory] = [new(1, 0, 0, CharacterSaves.ToSaved(sword, mods))] }));
            var loadedSaved = CharacterSaves.Load("ModHookSave")!.Inventories[PlayerInventories.MainInventory][0].Item;
            Assert.DoesNotContain(loadedSaved.Mods!, m => m.Section == ModSection.Hidden);
            var restored = CharacterSaves.FromSaved(loadedSaved, items);
            Assert.Equal("full", restored.ContentData?[key]);
            Assert.Equal(12, restored.RequiredLevel);
            Assert.Null((restored with { ContentData = new Dictionary<string, string> { [key] = "changed" } }).RequiredLevel);

            // 3. Derived extra mods flow through ItemModStats (global, local, Effect, AttributeRequirements, LevelRequirement),
            // HeistModifierMagnitudes, WornGrantedSkills, and GemSupports.ItemCandidates.
            var unsavedSword = restored with { RequiredLevel = null };
            var baseSword = unsavedSword with { ContentData = null };
            var globalWithExtra = ItemModStats.Sum([unsavedSword], mods);
            var globalBase = ItemModStats.Sum([baseSword], mods);
            // Explicit life 100 scaled by +50% explicit effect -> 150, plus derived hidden life 75 -> 225.
            Assert.Equal(225, globalWithExtra[Stat.BaseMaximumLife]);
            Assert.Equal(100, globalBase[Stat.BaseMaximumLife]);
            Assert.Equal(50, ItemModStats.LocalValue(unsavedSword, mods, Stat.LocalExplicitModEffectPlusPct));
            Assert.Equal(100, ItemModStats.LocalValue(unsavedSword, mods, Stat.LocalImplicitStatMagnitudePlusPct));
            // Implicit stat magnitude +100% scales the sword's implicit via HeistModifierMagnitudes.
            var baseImplicit = mods.ByHash(baseSword.Mods.First(m => m.Section == ModSection.Implicit).Hash)!;
            var scalableStat = baseImplicit.Stats.FirstOrDefault(s => s.Scalable && !s.Local);
            if (scalableStat is not null && globalBase.TryGetValue(scalableStat.Id, out int baseImpVal) && baseImpVal > 0)
                Assert.True(globalWithExtra[scalableStat.Id] > baseImpVal);
            var baseReq = ItemModStats.AttributeRequirements(items, baseSword, swordType);
            var scaledReq = ItemModStats.AttributeRequirements(items, unsavedSword, swordType);
            Assert.Equal((int)Math.Floor(baseReq.Str * 1.5), scaledReq.Str);
            Assert.Equal((int)Math.Floor(baseReq.Dex * 1.5), scaledReq.Dex);
            Assert.True(ItemModStats.LevelRequirement(unsavedSword, swordType.DropLevel, mods) >= highLevelMod.Level * 4 / 5);
            Assert.Contains(new WornGrantedSkills(Program.Skills, mods).For([(PlayerInventories.Weapon1, new(1, 0, 0, unsavedSword))]),
                g => g.ModRow == grantedSkillMod.Row);
            Assert.NotEmpty(new GemSupports("data").ItemCandidates(unsavedSword, mods));

            // 3b. Ambient league scoping isolates ItemModsWire, ItemExtraMods, and ItemModStats.LocalCached across leagues.
            var leagueWithMod = new LeagueRuntime(new League("CrucibleTest", "CrucibleTest", false, false), new HashSet<string>(["Game", ownerA]));
            var leagueWithoutMod = new LeagueRuntime(new League("StandardTest", "StandardTest", false, false), new HashSet<string>(["Game"]));
            var areaWithMod = new GameArea(1) { League = leagueWithMod };
            var areaWithoutMod = new GameArea(2) { League = leagueWithoutMod };
            var previousArea = GameArea.Own(areaWithMod);
            try
            {
                byte[] inLeagueFrame = wireItem.Payload();
                Assert.Equal((ushort)(0x0010 | 0x0008 | 0x0040 | 0x0080), (ushort)(inLeagueFrame[8] | (inLeagueFrame[9] << 8)));
                Assert.Equal(50, ItemModStats.LocalValue(unsavedSword, mods, Stat.LocalExplicitModEffectPlusPct));
                Assert.Equal(225, ItemModStats.Sum([unsavedSword], mods)[Stat.BaseMaximumLife]);

                GameArea.Own(areaWithoutMod);
                byte[] otherLeagueFrame = wireItem.Payload();
                Assert.Equal((ushort)0x0010, (ushort)(otherLeagueFrame[8] | (otherLeagueFrame[9] << 8)));
                Assert.Equal(0, ItemModStats.LocalValue(unsavedSword, mods, Stat.LocalExplicitModEffectPlusPct));
                Assert.Equal(100, ItemModStats.Sum([unsavedSword], mods)[Stat.BaseMaximumLife]);

                GameArea.Own(areaWithMod);
                Assert.Equal(50, ItemModStats.LocalValue(unsavedSword, mods, Stat.LocalExplicitModEffectPlusPct));
            }
            finally { GameArea.Own(previousArea); }

            // 4. Unloading the mod cleanly releases both hooks and invalidates ItemModStats.LocalCached immediately.
            GameEventOwners.Release(ownerA, GameEventOwners.ModuleRank);
            GameEventOwners.Release(ownerB, GameEventOwners.ModuleRank);
            GameEventOwners.Release(ownerBad, GameEventOwners.ModuleRank);
            Assert.Equal(0, ItemModStats.LocalValue(unsavedSword, mods, Stat.LocalExplicitModEffectPlusPct));
            Assert.Equal(100, ItemModStats.Sum([unsavedSword], mods)[Stat.BaseMaximumLife]);
            byte[] unloadedFrame = wireItem.Payload();
            Assert.Equal((ushort)0x0010, (ushort)(unloadedFrame[8] | (unloadedFrame[9] << 8)));

            // 5. Stackable items with ContentData are never collapsed/merged across drops, inventory, or stash.
            var chaosType = items.Find(CurrencyEffects.ChaosOrb)!;
            var taggedA = ItemCatalog.Create(chaosType) with { StackSize = 1, ContentData = new Dictionary<string, string> { [key] = "a" } };
            var taggedB = ItemCatalog.Create(chaosType) with { StackSize = 1, ContentData = new Dictionary<string, string> { [key] = "b" } };
            var plain = ItemCatalog.Create(chaosType) with { StackSize = 1 };
            var collapsed = ItemDrops.Stacked([new(taggedA, chaosType), new(taggedB, chaosType), new(plain, chaosType), new(plain, chaosType)]);
            Assert.Equal(3, collapsed.Count);
            Assert.Equal(2, collapsed.Single(d => d.Item.ContentData is null).Item.StackSize);

            var inv = PlayerInventories.For("StackGuardChar", items);
            PlayerInventories.Shape? Shape(Item i) => items.ByHash(i.TypeHash) is { } t ? new(t.Width, t.Height, t.Class, t.MaxStack) : null;
            int beforeInv = inv.Items(PlayerInventories.MainInventory).Count;
            var addedA = inv.AddStacked(PlayerInventories.MainInventory, taggedA, Shape);
            var addedB = inv.AddStacked(PlayerInventories.MainInventory, taggedB, Shape);
            Assert.Empty(addedA.Changed);
            Assert.Single(addedA.Added);
            Assert.Empty(addedB.Changed);
            Assert.Single(addedB.Added);
            Assert.Equal(beforeInv + 2, inv.Items(PlayerInventories.MainInventory).Count);

            var stash = AccountStash.For("StackGuardAcct", items);
            var stashAdd1 = stash.AddStacked(0, taggedA, Shape, out _);
            var stashAdd2 = stash.AddStacked(0, taggedB, Shape, out _);
            Assert.NotNull(stashAdd1);
            Assert.NotNull(stashAdd2);
            Assert.Empty(stashAdd2!.Changed);
            Assert.Single(stashAdd2.Added);
            Assert.Equal(2, stash.Inventory(0).Items.Count);
        }
        finally
        {
            GameEventOwners.Release(ownerA, GameEventOwners.ModuleRank);
            GameEventOwners.Release(ownerB, GameEventOwners.ModuleRank);
            GameEventOwners.Release(ownerBad, GameEventOwners.ModuleRank);
            PlayerInventories.Forget("StackGuardChar");
            AccountStash.Forget("StackGuardAcct");
            Program.SetGameLogic(previousLogic!);
            TestEnvironment.ReleaseOwnSaves();
        }
    }

    [Fact]
    public async Task Granted_passives_and_currency_use_hooks_integrate_with_equipment_stats_corruption_and_foresight()
    {
        var previousLogic = Program.GameLogicOrNull;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        string owner = $"test-passive-currency-{Guid.NewGuid():N}";
        string key = $"test.grant.{Guid.NewGuid():N}";
        string charName = $"HookPlayer{Guid.NewGuid():N}"[..20];
        TestEnvironment.OpenOwnSaves(charName);
        var player = new Player(new(1, "mod-hooks", 100, 100, 100, 100, null, []), 1, 1)
        {
            Character = { Name = charName, ClassRow = Program.Skills.RowOfClass(1), Experience = CharacterStats.ExperienceFor(100) },
            PlayerLife = 1000,
            PlayerMana = 1000,
            Instance = new(),
            Pools = CharacterStats.For(Program.Skills.ClassFor(Program.Skills.RowOfClass(1)), 100),
            LeagueModule = new(new League("Standard", "Standard", false, false), new HashSet<string>(["Game", owner])),
        };
        Program.DriveByServer(player, charName);
        try
        {
            var items = Program.Items;
            // Pick a real non-ascendancy notable with an unconditional life stat.
            var passiveNode = ClientTables.Table("PassiveSkills")
                .Select(r => Program.Passives.Find((ushort)r.Int("PassiveSkillGraphId")))
                .First(n => n is { IsNotable: true, IsAscendancy: false, IsKeystone: false }
                    && n.Stats.Any(s => s.Key == Stat.MaximumLifePlusPct && s.Value > 0))!;
            var trackedStat = passiveNode.Stats.First(s => s.Key == Stat.MaximumLifePlusPct && s.Value > 0);

            var wandType = items.Find("Metadata/Items/Weapons/OneHandWeapons/Wands/Wand1")!;
            var grantingWand = ItemCatalog.Create(wandType) with
            {
                ContentData = new Dictionary<string, string> { [key] = passiveNode.GraphId.ToString() },
            };
            var heavyWeaponType = items.All.First(t => t.Class == "Two Hand Axe" && items.Requirements(t).Str >= 100);
            var inactiveWeapon = ItemCatalog.Create(heavyWeaponType) with
            {
                ContentData = new Dictionary<string, string> { [key] = passiveNode.GraphId.ToString() },
            };

            GameEvents.GrantedPassives.Add(owner, (p, activeItems, granted) =>
            {
                if (!ReferenceEquals(p, player)) return;
                foreach (var item in activeItems)
                    if (item.ContentData?.TryGetValue(key, out string? raw) == true && ushort.TryParse(raw, out ushort id))
                        granted.Add(id);
            });

            // 1. Active item grants passive stats; allocating the same passive does not double-count; inactive item does not grant.
            var baseStats = Game.EquipmentStatSources(player, [], [], 100).Sources;
            int baseline = baseStats.GetValueOrDefault(trackedStat.Key);

            var withGrant = Game.EquipmentStatSources(player, [(PlayerInventories.Weapon1, new(10, 0, 0, grantingWand))], [], 100).Sources;
            Assert.Equal(baseline + trackedStat.Value, withGrant.GetValueOrDefault(trackedStat.Key));

            var deduplicated = Game.EquipmentStatSources(player, [(PlayerInventories.Weapon1, new(10, 0, 0, grantingWand))], [passiveNode.GraphId], 100).Sources;
            Assert.Equal(baseline + trackedStat.Value, deduplicated.GetValueOrDefault(trackedStat.Key));

            var withInactive = Game.EquipmentStatSources(player, [(PlayerInventories.Weapon1, new(11, 0, 0, inactiveWeapon))], [], 1);
            Assert.Contains(11u, withInactive.Inactive);
            Assert.Equal(baseline, withInactive.Sources.GetValueOrDefault(trackedStat.Key));

            // 1b. GrantedPassives attribute inputs participate in ResolveEquipment without double-counting:
            // an active granting item qualifies other gear, an inactive item cannot bootstrap itself, and an active
            // granting item self-sustains.
            var strNotable = ClientTables.Table("PassiveSkills")
                .Select(r => Program.Passives.Find((ushort)r.Int("PassiveSkillGraphId")))
                .First(n => n is { IsNotable: true, IsAscendancy: false, IsKeystone: false }
                    && n.Stats.Any(s => s.Key == Stat.BaseStrength && s.Value >= 30)
                    && n.Stats.All(s => !AttributeModifiers.IsInput(s.Key) || s.Key == Stat.BaseStrength))!;
            int strBonus = strNotable.Stats.Where(s => s.Key == Stat.BaseStrength).Sum(s => s.Value);
            var classBase = Program.Skills.ClassFor(player.Character.ClassRow);
            var strGearType = items.All.First(t => t.Supported && t.Class == "Body Armour" && t.DropLevel <= 100
                && items.Requirements(t) is var r && r.Str > classBase.Strength && r.Str <= classBase.Strength + strBonus
                && r.Dex <= classBase.Dexterity && r.Int <= classBase.Intelligence
                && ItemModStats.Attributes(ItemCatalog.Create(t), items.Mods).Str == 0);
            var plainStrGear = ItemCatalog.Create(strGearType);
            var selfGrantStrGear = plainStrGear with { ContentData = new Dictionary<string, string> { [key] = strNotable.GraphId.ToString() } };
            var strGrantingWand = ItemCatalog.Create(wandType) with
            {
                ContentData = new Dictionary<string, string> { [key] = strNotable.GraphId.ToString() },
            };

            // Equip plain Str armour -> inactive (recorded in InactiveItems).
            var equipInv = Game.ItemsOf(player);
            var wornArmour = equipInv.Add(PlayerInventories.BodyArmour, 0, 0, plainStrGear);
            _ = Game.CharacterStatSources(player, [], 100);
            var inactiveCheck = Game.EquipmentStatSources(player, [(PlayerInventories.BodyArmour, wornArmour)], [], 100);
            Assert.Contains(wornArmour.Id, inactiveCheck.Inactive);

            // While already inactive in InactiveItems, granting Str on itself cannot self-bootstrap it back on.
            var stillInactive = Game.EquipmentStatSources(player, [(PlayerInventories.BodyArmour, wornArmour with { Item = selfGrantStrGear })], [], 100);
            Assert.Contains(wornArmour.Id, stillInactive.Inactive);

            // Equipping an active wand that grants the Str notable qualifies the armour with exact (non-doubled) Str.
            var wornWand = equipInv.Add(PlayerInventories.Weapon1, 0, 0, strGrantingWand);
            _ = Game.CharacterStatSources(player, [], 100);
            var qualified = Game.EquipmentStatSources(player, [(PlayerInventories.BodyArmour, wornArmour), (PlayerInventories.Weapon1, wornWand)], [], 100);
            Assert.DoesNotContain(wornArmour.Id, qualified.Inactive);
            Assert.Equal(classBase.Strength + strBonus, qualified.Attributes.Apply(classBase.Strength, classBase.Dexterity, classBase.Intelligence).Strength);

            // Now that the armour is active (not in InactiveItems), removing the wand lets a self-granting armour self-sustain.
            equipInv.Remove(PlayerInventories.Weapon1, wornWand.Id);
            var selfSustained = Game.EquipmentStatSources(player, [(PlayerInventories.BodyArmour, wornArmour with { Item = selfGrantStrGear })], [], 100);
            Assert.DoesNotContain(wornArmour.Id, selfSustained.Inactive);
            Assert.Equal(classBase.Strength + strBonus, selfSustained.Attributes.Apply(classBase.Strength, classBase.Dexterity, classBase.Intelligence).Strength);
            equipInv.Remove(PlayerInventories.BodyArmour, wornArmour.Id);
            _ = Game.CharacterStatSources(player, [], 100);

            // Releasing the hook invalidates StatSourcesCache and removes the granted passive immediately.
            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
            var afterUnload = Game.EquipmentStatSources(player, [(PlayerInventories.Weapon1, new(10, 0, 0, grantingWand))], [], 100).Sources;
            Assert.Equal(baseline, afterUnload.GetValueOrDefault(trackedStat.Key));

            // 2. CurrencyUse carries full currency Item (GemExperience + ContentData), works on corrupted targets,
            // supports Refusal without spending, and integrates with Hinekora's Lock foresight preview (Preview == true).
            var customCurrencyType = items.All.First(t => t.Components.Contains("StoredExperience") && t.MaxStack >= 1)
                ?? items.Find("Metadata/Items/Currency/CurrencyIdentification")!;
            var customOrb = ItemCatalog.Create(customCurrencyType) with
            {
                StackSize = 1,
                GemExperience = 12345,
                ContentData = new Dictionary<string, string> { [key] = "orb" },
            };
            var corruptedTarget = ItemCatalog.Create(wandType) with
            {
                Corrupted = true,
                ContentData = new Dictionary<string, string> { [key] = "xp:0" },
            };
            var foreseeTarget = ItemCatalog.Create(wandType) with
            {
                Foreseeing = true,
                ForeseeSeed = 777,
                ContentData = new Dictionary<string, string> { [key] = "xp:0" },
            };
            var refusedTarget = ItemCatalog.Create(wandType) with
            {
                ContentData = new Dictionary<string, string> { [key] = "refuse" },
            };

            var inv = Game.ItemsOf(player);
            var orbPlaced = inv.Add(PlayerInventories.MainInventory, 0, 0, customOrb);
            var orb2Placed = inv.Add(PlayerInventories.MainInventory, 1, 0, customOrb);
            var corruptedPlaced = inv.Add(PlayerInventories.MainInventory, 2, 0, corruptedTarget);
            var foreseePlaced = inv.Add(PlayerInventories.MainInventory, 4, 0, foreseeTarget);
            var refusedPlaced = inv.Add(PlayerInventories.MainInventory, 6, 0, refusedTarget);
            uint mainInvId = PlayerInventories.InventoryId(PlayerInventories.MainInventory);

            bool sawPreviewTrue = false;
            GameEvents.CurrencyUse.Add(owner, ctx =>
            {
                if (!ReferenceEquals(ctx.Player, player) || ctx.Currency.ContentData?.GetValueOrDefault(key) != "orb")
                    return Task.CompletedTask;
                if (ctx.Target.ContentData?.GetValueOrDefault(key) == "refuse")
                {
                    ctx.Refusal = "target refused by mod";
                    return Task.CompletedTask;
                }
                if (ctx.Preview) sawPreviewTrue = true;
                ctx.Result = ctx.Target with
                {
                    ContentData = new Dictionary<string, string> { [key] = $"xp:{ctx.Currency.GemExperience}" },
                };
                return Task.CompletedTask;
            });

            // Refusal leaves both currency and target untouched.
            await Game.UseItemOn(player, new(mainInvId, orbPlaced.Id, mainInvId, refusedPlaced.Id), "");
            Assert.NotNull(inv.Items(PlayerInventories.MainInventory).FirstOrDefault(i => i.Id == orbPlaced.Id));
            Assert.Equal("refuse", inv.Items(PlayerInventories.MainInventory).Single(i => i.Id == refusedPlaced.Id).Item.ContentData?[key]);

            // Corrupted target succeeds, reads currency.GemExperience, and consumes the orb.
            await Game.UseItemOn(player, new(mainInvId, orbPlaced.Id, mainInvId, corruptedPlaced.Id), "");
            Assert.Null(inv.Items(PlayerInventories.MainInventory).FirstOrDefault(i => i.Id == orbPlaced.Id));
            var updated = inv.Items(PlayerInventories.MainInventory).Single(i => i.Id == corruptedPlaced.Id).Item;
            Assert.Equal("xp:12345", updated.ContentData?[key]);

            // Hinekora foresight preview (C→S 0x029d) runs CurrencyUse with Preview == true and clears Foreseeing on preview.
            var packet = new byte[InstanceItems.CurrencyApplicationForesightRequestLength];
            packet[0] = (byte)(InstanceItems.CurrencyApplicationForesightRequestId >> 8);
            packet[1] = (byte)(InstanceItems.CurrencyApplicationForesightRequestId & 0xff);
            packet[2] = 0; packet[3] = 42;
            static void WriteU32(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
            WriteU32(packet, 4, mainInvId);
            WriteU32(packet, 8, orb2Placed.Id);
            WriteU32(packet, 12, mainInvId);
            WriteU32(packet, 16, foreseePlaced.Id);
            await Game.OnClientMessages([(InstanceItems.CurrencyApplicationForesightRequestId, packet)], [], player, 0);
            Assert.True(sawPreviewTrue);
            Assert.NotNull(player.ForesightRequest?.Preview);
            Assert.False(player.ForesightRequest!.Value.Preview!.Foreseeing);
            Assert.Equal("xp:12345", player.ForesightRequest.Value.Preview.ContentData?[key]);

            // 3. CurrencyCrafted runs after vanilla/bench transforms (Ancient Orb, Hinekora foresight, Deepwater bench),
            // carries extensible context, ignores null Result assignments, and does not double-run on cached foresight commit.
            var ancientType = items.Find(CurrencyEffects.AncientOrb)!;
            var uniques = Game.UniquesFor(player);
            var reforgeableUniqueDef = uniques.All.First(def =>
            {
                if (def.EncounterOnly || def.Corrupted || def.Name.StartsWith("Replica ", StringComparison.Ordinal)) return false;
                if (items.Find(def.BaseTypeId) is not { Supported: true, Width: <= 2, Height: <= 4 } bt || !ItemDrops.EquipmentClasses.Contains(bt.Class)) return false;
                return uniques.Create(def, new Random(1)) is { } sample
                    && uniques.Reforge(sample, Game.DropsFor(player).UniqueWeight, new Random(2)) is not null;
            });
            var ancientTarget = uniques.Create(reforgeableUniqueDef, new Random(3))! with
            {
                ContentData = new Dictionary<string, string> { [key] = "preserve-me" },
            };
            var ancientForeseeTarget = ancientTarget with { Foreseeing = true, ForeseeSeed = 919 };
            var ancientOrb1 = inv.Add(PlayerInventories.MainInventory, 0, 2, ItemCatalog.Create(ancientType) with { StackSize = 1 });
            var ancientOrb2 = inv.Add(PlayerInventories.MainInventory, 1, 2, ItemCatalog.Create(ancientType) with { StackSize = 1 });
            var ancientTargetPlaced = inv.Add(PlayerInventories.MainInventory, 8, 0, ancientTarget);
            var ancientForeseePlaced = inv.Add(PlayerInventories.MainInventory, 10, 0, ancientForeseeTarget);

            int craftedCalls = 0;
            bool craftedSawPreview = false;
            bool craftedSawNullCurrency = false;
            GameEvents.CurrencyCrafted.Add(owner, ctx =>
            {
                if (!ReferenceEquals(ctx.Player, player) || ctx.CurrencyTypeHash != ancientType.Hash) return;
                craftedCalls++;
                if (ctx.Preview) craftedSawPreview = true;
                if (ctx.Currency is null) craftedSawNullCurrency = true;
                // Null assignment must be ignored so a misbehaving subscriber cannot drop the crafted item.
                ctx.Result = null!;
                Assert.NotNull(ctx.Result);
                if (ctx.Before.ContentData?.TryGetValue(key, out string? tag) == true)
                {
                    Assert.Null(ctx.Result.ContentData); // UniqueCatalog.Reforge does not blindly copy ContentData.
                    ctx.Result = ctx.Result with
                    {
                        ContentData = new Dictionary<string, string> { [key] = $"{tag}:carried" },
                    };
                }
            });

            // 3a. Normal Ancient Orb use via UseItemOn.
            await Game.UseItemOn(player, new(mainInvId, ancientOrb1.Id, mainInvId, ancientTargetPlaced.Id), "");
            Assert.Equal(1, craftedCalls);
            var reforgedInInv = inv.Items(PlayerInventories.MainInventory).Single(i => i.Id == ancientTargetPlaced.Id).Item;
            Assert.Equal("preserve-me:carried", reforgedInInv.ContentData?[key]);

            // 3b. Hinekora foresight preview + commit runs CurrencyCrafted once on preview and commits that exact preview.
            WriteU32(packet, 4, mainInvId);
            WriteU32(packet, 8, ancientOrb2.Id);
            WriteU32(packet, 12, mainInvId);
            WriteU32(packet, 16, ancientForeseePlaced.Id);
            await Game.OnClientMessages([(InstanceItems.CurrencyApplicationForesightRequestId, packet)], [], player, 0);
            Assert.True(craftedSawPreview);
            Assert.Equal(2, craftedCalls);
            Assert.Equal("preserve-me:carried", player.ForesightRequest?.Preview?.ContentData?[key]);
            await Game.UseItemOn(player, new(mainInvId, ancientOrb2.Id, mainInvId, ancientForeseePlaced.Id), "");
            Assert.Equal(2, craftedCalls); // Cached foresight preview committed without running CurrencyCrafted twice.
            var committedForesee = inv.Items(PlayerInventories.MainInventory).Single(i => i.Id == ancientForeseePlaced.Id).Item;
            Assert.Equal("preserve-me:carried", committedForesee.ContentData?[key]);
            Assert.False(committedForesee.Foreseeing);

            // 3c. Bench roll (DeepwaterCrafting.ApplyCraftCurrency) also invokes CurrencyCrafted with Currency == null.
            var benchRolled = GameServer.Modules.Deepwater.DeepwaterCrafting.ApplyCraftCurrency(player, ancientType, ancientTarget, items.ByHash(ancientTarget.TypeHash), new Random(7));
            Assert.NotNull(benchRolled);
            Assert.True(craftedSawNullCurrency);
            Assert.Equal("preserve-me:carried", benchRolled!.ContentData?[key]);
        }
        finally
        {
            player.Closed = true;
            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
            PlayerInventories.Forget(charName);
            Program.SetGameLogic(previousLogic!);
            TestEnvironment.ReleaseOwnSaves();
        }
    }
}
