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
