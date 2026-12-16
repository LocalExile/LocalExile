using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class ExecutableModSkillsTests : IDisposable
{
    const string Owner = "test-custom-skills";
    readonly ItemCatalog items = Program.Items;
    readonly SkillCatalog skills = Program.Skills;
    readonly StatCatalog stats = Program.Stats;
    readonly ushort[] pool;
    readonly GemSupports supports;
    public ExecutableModSkillsTests()
    {
        Program.Skills ??= new();
        Program.Stats ??= new();
        pool = Game.GemSkillIdPool;
        supports = Game.Supports;
    }

    readonly string name = Guid.NewGuid().ToString("N");
    readonly Player player = new(new(1, "Test", 1000, 1000, 123, 87, null, []), 1, 1)
    {
        LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>([Owner])),
        PlayerLife = 100,
    };

    static void Unload() => GameEventOwners.Release(Owner, GameEventOwners.ModuleRank);
    public void Dispose()
    {
        Unload();
        ClientTables.ClearOverlay();
        Game.GemSkillIdsOf.TryRemove(name, out _);
        PlayerInventories.Forget(name);
        AccountStash.Forget(name);
        Program.Skills = skills;
        Program.Items = items;
        Program.Stats = stats;
        Game.Supports = supports;
        Game.GemSkillIdPool = pool;
    }

    static ClientTable Table(string id, params Dictionary<string, object?>[] rows) => ClientTable.FromRows(id, rows);
    static Dictionary<string, object?> Row(params (string Key, object? Value)[] values) => values.ToDictionary();
    static Dictionary<string, object?> Effect(string id, int row, int[]? allowed = null, int[]? added = null, int[]? excluded = null) =>
        Row(("Id", id), ("StatSet1", row), ("ActiveSkill", allowed is null ? 0 : null), ("IsSupport", allowed is not null),
            ("CannotBeSupported", false), ("IgnoreMinionTypes", false), ("SupportsGemsOnly", false),
            ("AllowedActiveSkillTypes", allowed ?? []), ("AddedActiveSkillTypes", added ?? []),
            ("ExcludedActiveSkillTypes", excluded ?? []), ("SupportWeaponRestrictions", Array.Empty<int>()));
    static Dictionary<string, object?> Base(string id, int hash) =>
        Row(("Id", id), ("HASH32", hash), ("Name", id), ("Width", 1), ("Height", 1), ("ItemVisualIdentity", 0),
            ("DropLevel", 1), ("ModDomain", 0), ("InheritsFrom", "Gem"), ("TagsKeys", Array.Empty<int>()));
    static Dictionary<string, object?> Gem(int row, bool support, bool vaal, params int[] variants) =>
        Row(("BaseItemTypesKey", row), ("GemVariants", variants), ("IsSupport", support), ("IsVaalVariant", vaal),
            ("ItemExperienceType", 0), ("GemColour", 3), ("MtxSlotTypes", Array.Empty<int>()));

    void Load()
    {
        ClientTable[] tables =
        [
            Table("ActionTypes", Row(("Id", "TestAction"), ("HASH16", 0xc148))),
            Table("ActiveSkills", Row(("Id", "Nova"), ("IsManuallyCasted", true), ("ActiveSkillTypes", new[] { 2 }), ("MinionActiveSkillTypes", Array.Empty<int>()))),
            Table("GrantedEffects", Effect("Nova", 0), Effect("Convert", 1, [2], [3]), Effect("Extra", 2, [3]),
                Effect("Exclude", 3, [2], excluded: [3]), Effect("VaalNova", 4), Effect("NovaAlt", 5)),
            Table("GrantedEffectsPerLevel", [.. Enumerable.Range(0, 6).Select(i => Row(("GrantedEffect", i), ("Level", 1),
                ("CostMultiplier", 110), ("AttackSpeedMultiplier", 0), ("VaalSouls", i == 4 ? 8 : 0), ("VaalStoredUses", 1)))]),
            Table("GrantedEffectStatSetsPerLevel", [.. Enumerable.Range(0, 6).Select(i => Row(("StatSet", i), ("GemLevel", 1)))]),
            Table("GrantedEffectQualityStats", Row(("GrantedEffectsKey", 0), ("StatsKeys", new[] { 45 }), ("StatsValuesPermille", new[] { 500 }))),
            Table("BaseItemTypes", Base("Nova", 11), Base("Convert", 12), Base("VaalNova", 13)),
            Table("ItemVisualIdentity", Row(("HASH16", 42), ("Id", "Gem"))),
            Table("item_types", Row(("type", "Gem"), ("components", new[] { "Base", "SkillGem" }), ("read", 2), ("tags", null))),
            Table("SkillGems", Gem(0, false, false, 0, 3), Gem(1, true, false, 1), Gem(2, false, true, 2)),
            Table("GemEffects", Row(("Name", "Nova"), ("GrantedEffect", 0)), Row(("Name", "Convert"), ("GrantedEffect", 1)),
                Row(("Name", "VaalNova"), ("GrantedEffect", 4), ("GrantedEffect2", 0)),
                Row(("Name", "Nova of Light"), ("GrantedEffect", 5))),
            Table("ItemExperiencePerLevel", Row(("ItemCurrentLevel", 1), ("Experience", 0), ("ItemExperienceType", 0)),
                Row(("ItemCurrentLevel", 2), ("Experience", 100), ("ItemExperienceType", 0))),
            Table("ItemExperienceTypes", Row(("Id", "Custom"))),
            Table("Mods"), Table("PassiveTreeExpansionJewels"), Table("Characters"), Table("vendor_gems"), Table("IndexableSupportGems"),
            Table("QuestFlags"), Table("QuestRewards"), Table("QuestRewardOffers", Row(("QuestFlag", null))),
        ];
        var map = ContentRowMap.Parse("""
            {"schemaVersion":1,"digest":"tests","tables":{"BaseItemTypes":{"stockRowCount":0,"mergedRowCount":3,
            "entries":{"Nova":{"rowIndex":0},"Convert":{"rowIndex":1},"VaalNova":{"rowIndex":2}}}}}
            """);
        new MergedContentSnapshot(map, tables.ToDictionary(t => t.Name)).Apply();
        Program.Stats = new();
        Program.Skills = new();
        Program.Items = new();
        Game.Supports = new();
        Game.GemSkillIdPool = [.. Program.Skills.SkillIds().Where(Program.Skills.IsGemSkill)];
    }

    [Fact]
    public void Dynamic_pool_preserves_96_mixed_sources_and_reserves_action_and_fixed_ids()
    {
        using var tables = ClientTables.Use(Table("ActionTypes", Row(("Id", "Action"), ("HASH16", 0xc148))));
        var catalog = new SkillCatalog();
        var ids = catalog.SkillIds().Where(catalog.IsGemSkill).ToArray();
        Assert.Contains((ushort)0x3fff, ids);
        foreach (ushort reserved in new ushort[] { 0x102, 0x148, 0x266, 0x300, 0xb00, 0x2909, 0x37d9, 0x8300, 0x8b00 })
            Assert.DoesNotContain(reserved, ids);
        var gems = Enumerable.Range(0, 96).Select(i => new GemSkillIds.Gem((uint)i, 0, i, (GemSkillIds.SourceKind)(i % 4))).ToArray();
        var allocator = new GemSkillIds();
        var before = allocator.Assign(gems, ids);
        Assert.DoesNotContain(null, before);
        Assert.Equal(96, before.Distinct().Count());
        Assert.Equal(before.Reverse(), allocator.Assign([.. gems.Reverse()], ids));
        var pinned = allocator.Assign(gems, ids, new Dictionary<GemSkillIds.Gem, ushort> { [gems[^1]] = before[0]!.Value });
        Assert.Equal(before[0], pinned[0]);
        Assert.Null(pinned[^1]);
        Assert.Equal(96, pinned.Distinct().Count());
    }

    [Fact]
    public void Merged_gems_level_acquire_quality_and_apply_support_type_changes_in_either_order()
    {
        Load();
        var item = ItemCatalog.Create(Program.Items.ById("Nova")!);
        Assert.Equal(1, Program.Items.GemLevel(item));
        Assert.Equal(2, Program.Items.GemLevel(item with { GemExperience = 100 }));
        Assert.Equal([5], Program.Items.GemEffects(item with { GemVariant = 1 }));
        Assert.Equal([4, 0], Program.Items.GemEffects(ItemCatalog.Create(Program.Items.ById("VaalNova")!)));
        Assert.Empty(Program.Items.GemEffects(ItemCatalog.Create(Program.Items.ById("Convert")!)));
        Assert.Equal(10, Program.Skills.EffectStats(0, 1, 20).ToDictionary()[46]);
        Assert.Equal(8, Program.Skills.VaalBudget(4, 1)!.Value.BaseCost);
        var applied = Game.Supports.Resolve(0, [new(2, 1, 0, 0), new(1, 1, 0, 1), new(3, 1, 0, 2)], Program.Skills);
        Assert.Equal(["Extra", "Convert"], applied.Select(s => s.Effect.Id));
        using var rule = GameHooks.RegisterSupportModifier(Owner, "Convert", (_, _, _, gem) =>
            gem with { Stats = new Dictionary<uint, int>(gem.Stats) { [42] = 77 } });
        var source = new Game.SupportedGem(0, 1, 0, applied, new Dictionary<uint, int>());
        Assert.Equal(77, SkillExecutionRegistry.Modify(player, 300, source).Stats[42]);
        Unload();
        Assert.Same(source, SkillExecutionRegistry.Modify(player, 300, source));
    }

    [Fact]
    public void Merged_item_and_passive_grants_coexist_with_a_dual_gem_and_many_mod_grants()
    {
        Load();
        var merged = MergedContentSnapshot.Current!;
        var tables = merged.Tables.ToDictionary();
        tables["Mods"] = Table("Mods", Row(("Id", "GrantsNova"), ("HASH16", 123), ("Name", "Grants Nova"),
            ("Domain", 1), ("GenerationType", 1), ("Level", 1), ("IsEssenceOnlyModifier", false),
            ("GrantedEffectsPerLevelKeys", new[] { 5, 1 })));
        tables["Stats"] = Table("Stats");
        tables["PassiveSkills"] = Table("PassiveSkills", Row(("PassiveSkillGraphId", 33), ("GrantedEffectsPerLevel", 0)));
        new MergedContentSnapshot(merged.Map, tables).Apply();
        var host = ItemCatalog.Create(Program.Items.ById("Nova")!) with
        {
            Mods = [new(ModSection.Explicit, 123, [])],
            Sockets = [new(SocketColour.Blue, ItemCatalog.Create(Program.Items.ById("VaalNova")!))],
        };
        (byte, InventoryItem)[] equipment = [(PlayerInventories.Helmet, new(23, 0, 0, host))];
        var worn = new WornGrantedSkills(Program.Skills, new ModCatalog()).For(equipment);
        Assert.Equal("Convert", Assert.Single(worn, g => g.Support).EffectId);
        var passive = new PassiveGrantedSkills(Program.Skills).For([33]);
        var mods = Enumerable.Range(0, 80).Select(i => new ModSkillGrant(Owner, $"key/{i}", "Nova")).ToArray();
        var rows = Game.PlayerSkillSourcesAt(name, equipment, null, player.LeagueModule!, passive,
            [.. worn.Where(g => !g.Support)], mods);
        Assert.Equal(84, rows.Select(s => s.Id).Distinct().Count());
        Assert.Equal([4, 0], rows.Where(s => s.SourceGem is not null).Select(s => s.Effect));
        Assert.Equal(5, Assert.Single(rows, s => s.WornGrant is not null).Effect);
        Assert.Equal(0, Assert.Single(rows, s => s.PassiveGrant is not null).Effect);
        Assert.All(rows, row => Assert.True(Program.Skills.IsGemSkill(row.Id)));
    }

    [Fact]
    public void Rich_and_wire_grants_share_one_executable_source_list_and_unload_together()
    {
        Load();
        GameEvents.RegisterSkillGrants(Owner, _ => [new("ignored", "test", "Nova", Quality: 12, LinkedSupportEffectIds: ["Convert"])]);
        GameEvents.GrantedSkills.Add(Owner, _ => [Program.Skills.Find(0x103, "NovaAlt", 1)!, Program.Skills.Find(0x8300, "Nova", 1)!]);
        IReadOnlyList<Game.PlayerSkillSource> Sources() => Game.PlayerSkillSourcesAt(name, [], null, player.LeagueModule!,
            [], [], GameEvents.ResolveSkillGrants(player, Program.Skills));
        var all = Sources();
        Assert.Equal(2, all.Count);
        Assert.All(all, row => Assert.Equal(GemSkillIds.SourceKind.ModGrant, row.Identity.Source));
        Assert.Equal("NovaAlt", all.Single(row => row.Id == 0x103).Name);
        Assert.DoesNotContain(all, row => row.Id == 0x8300);
        var rich = all.Single(row => row.Quality == 12);
        Assert.Equal(Owner, rich.ModGrant!.Owner);
        Assert.NotEqual(0x103, rich.Id);
        Assert.Equal(all.Select(row => row.Id), Sources().Select(row => row.Id));
        var lifetime = player.GemSourceLifetimes.Capture(rich.Identity);
        var marker = new GemSourceLifetimes.SourceStore().Capture(all[0].Identity)!;
        Assert.True(player.GemSourceLifetimes.IsCurrent(lifetime));
        Unload();
        Assert.False(player.GemSourceLifetimes.IsCurrent(lifetime));
        Assert.True(marker.Retired);
        Assert.Empty(Sources());
    }

    [Fact]
    public void Vendor_drop_and_reward_rules_revert_in_already_loaded_catalogues()
    {
        Load();
        var rewards = QuestRewardCatalog.Load();
        var vendor = new GemVendorStock(Program.Items, rewards, NpcCatalog.Load(), Program.Skills);
        const string npc = "Metadata/NPC/Act1/Nessa";
        GemVendorStock.Register(Owner, new("Nessa", "Nova", "done", 2, 5));
        GemSources.RegisterOverlay(Owner, "Nova");
        GemSources.RegisterReward(Owner, 0, new(41, 1, 1, 1, [2]));
        Assert.Empty(vendor.Stock(npc, 2, new HashSet<string>(), level: 5));
        Assert.Empty(vendor.Stock(npc, 2, new HashSet<string> { "done" }, level: 4));
        Assert.Empty(vendor.Stock(npc, 1, new HashSet<string> { "done" }, level: 5));
        Assert.Equal([0], vendor.Stock(npc, 2, new HashSet<string> { "done" }, level: 5));
        Assert.Equal(41u, Assert.Single(rewards.Choices(0, 2)).Id);
        Assert.Empty(rewards.Choices(0, 1));
        Assert.Contains(0, GemSources.DropPool(Program.Items));
        Unload();
        Assert.Empty(vendor.Stock(npc, 2, new HashSet<string> { "done" }, level: 5));
        Assert.Empty(rewards.Choices(0, 2));
        Assert.Empty(GemSources.DropPool(Program.Items));
    }

    [Fact]
    public void Socketed_gem_survives_missing_content_and_resave()
    {
        Load();
        var saved = new CharacterSaves.SavedItem(11, Sockets: [new(SocketColour.Blue,
            new(111, GemExperience: 80, Quality: 12, GemVariant: 1))]);
        var host = CharacterSaves.FromSaved(saved, Program.Items);
        Assert.Null(host.Sockets[0].Gem);
        Assert.True(host.Sockets[0].HasUnavailableGem);
        var socket = host.Sockets[0];
        Assert.True(socket.HasAnyGem);
        Assert.NotEqual(new ItemSocket(socket.Colour), socket);
        Assert.Equal(socket, socket with { });
        var recoloured = CurrencyEffects.Chromatic(host, default, new Random(0))!;
        Assert.True(recoloured.Sockets[0].HasUnavailableGem);
        var again = CharacterSaves.ToSaved(recoloured);
        Assert.Equal(saved.Sockets![0].Gem, again.Sockets![0].Gem);
        using var gem = Program.Items.Register(Owner, new(111, "TestGem", "TestGem", 111, 1, 1, 1, ["Base", "SkillGem"], 0));
        Assert.Equal(80, CharacterSaves.FromSaved(again, Program.Items).Sockets[0].Gem!.GemExperience);
    }

    [Fact]
    public void Loose_gem_returns_to_a_free_cell_without_overwriting_new_items()
    {
        Load();
        const byte bag = PlayerInventories.MainInventory;
        var catalog = Program.Items;
        var gem = new ItemCatalog.BaseType(111, "TestGem", "TestGem", 111, 1, 1, 1, ["Base", "SkillGem"], 0);
        CharacterSaves.SetInventories(name, new() { [bag] = [new(1, 0, 0,
            CharacterSaves.ToSaved(ItemCatalog.Create(gem) with { GemExperience = 80, Quality = 12 }))] });
        var unavailable = PlayerInventories.For(name, catalog);
        Assert.Empty(unavailable.Items(bag));
        unavailable.Add(bag, 0, 0, ItemCatalog.Create(catalog.ById("Nova")!));
        PlayerInventories.Forget(name);
        using var handle = catalog.Register(Owner, gem);
        var restored = PlayerInventories.For(name, catalog).Items(bag);
        Assert.Equal(2, restored.Count);
        var recovered = Assert.Single(restored, i => i.Id == 1);
        Assert.Equal(80, recovered.Item.GemExperience);
        Assert.Equal(12, recovered.Item.Quality);
        Assert.True(recovered.X != 0 || recovered.Y != 0);
    }

    [Fact]
    public void Stash_keeps_missing_gems_across_tab_edits()
    {
        Load();
        var catalog = Program.Items;
        var gem = new ItemCatalog.BaseType(111, "TestGem", "TestGem", 111, 1, 1, 1, ["Base", "SkillGem"], 0);
        static PlayerInventories.Shape? Shape(Item _) => new(1, 1, "");
        uint id;
        using (catalog.Register(Owner, gem))
        {
            var original = AccountStash.For(name, catalog);
            id = original.NewItemId();
            Assert.NotNull(original.Place(0, 0, 0, new(id, 0, 0, ItemCatalog.Create(gem)), Shape, out _));
        }
        AccountStash.Forget(name);
        var missing = AccountStash.For(name, catalog);
        Assert.Null(missing.Find(id));
        var other = new InventoryItem(missing.NewItemId(), 0, 0, ItemCatalog.Create(catalog.ById("Nova")!));
        Assert.NotNull(missing.Place(0, 0, 0, other, Shape, out _));
        AccountStash.Forget(name);
        using var handle = catalog.Register(Owner, gem);
        var restored = AccountStash.For(name, catalog);
        var returned = restored.Find(id)!.Value.Item;
        Assert.True(returned.X != 0 || returned.Y != 0);
        Assert.NotNull(restored.Find(other.Id));
    }

    [Fact]
    public void Animation_cache_and_nested_runtime_overrides_revert_on_release()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var contacts = new AnimationContacts(_ => null);
            File.WriteAllText(Path.Combine(temp.FullName, "content-row-map.json"), """{"schemaVersion":1,"tables":{}}""");
            string path = Path.Combine(temp.FullName, "animation-contacts.json");
            File.WriteAllText(path, """
                {"schemaVersion":1,"rigs":{"rig":{"clips":{"spell_projectile_wand":{"lengthMs":800,
                "contactsMs":[320,500],"positions":[[1,2,3]],"events":{"lock_cancelling":[330]}}},
                "actions":{"Unarmed":{"Cast":[{"animation":"part"}]}},"views":{"part":{"source":"spell_projectile_wand","beginMs":100}},
                "meleeWindows":{"spell_projectile_wand":[[310,480]]}}}}
                """);
            MergedContentLoader.Load(temp.FullName)!.Apply();
            Assert.Equal(.4, contacts.SpellRelease("rig"));
            var cast = contacts.ActionClip("rig", default, "Cast", 0)!.Value;
            Assert.Equal(220, cast.ContactMs);
            Assert.Equal(380, cast.MeleeUntilMs);
            AnimationContacts.RegisterClipContacts(Owner, "rig", "spell_projectile_wand", new(1000, [600]));
            using (AnimationContacts.RegisterClipContacts(Owner, "rig", "spell_projectile_wand", new(700, [350])))
                Assert.Equal(.5, contacts.SpellRelease("rig"));
            Assert.Equal(.6, contacts.SpellRelease("rig"));
            Unload();
            Assert.Equal(.4, contacts.SpellRelease("rig"));
            File.WriteAllText(path, """{"schemaVersion":2,"rigs":{}}""");
            Assert.Throws<InvalidDataException>(() => MergedContentLoader.Load(temp.FullName));
            Assert.Equal(.4, contacts.SpellRelease("rig"));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void Projectile_recipe_can_override_native_prediction_and_object_hash()
    {
        GameHooks.RegisterProjectileSkill(Owner, "BurningArrow", new("Metadata/Projectiles/Example",
            new((_, _, _) => new("Example") { Count = 3 })) { ClientDrawsPrimaryProjectile = false, ObjectTypeHash = 12345 });
        Assert.False(Game.ClientDrawsPrimaryProjectile(true, "BurningArrow"));
        var recipe = Game.ProjectileDefinition("BurningArrow")!;
        Assert.Equal(3, recipe.Parameters.Resolve(_ => 0, 100, false).Count);
        Assert.Equal(12345u, recipe.ObjectTypeHash);
        Game.LoadProjectilesData();
        var projectile = new ProjectileObject(recipe.Metadata, 12, 15);
        Assert.Equal(InstanceEntities.CreateInWakeZone(1, 12345, projectile.Blob(), headerU32: uint.MaxValue),
            Game.CreateProjectileObject(1, projectile, recipe.ObjectTypeHash));
        Unload();
        Assert.True(Game.ClientDrawsPrimaryProjectile(false, "BurningArrow"));
    }

    [Fact]
    public async Task Stacking_buff_uses_behaviour_payload_and_expires_at_its_deadline()
    {
        Program.Stats = new();
        BuffRows.RegisterOverlay(Owner, new(60001, "stackable", false, false, [42], 1, 2, false)
            { Behaviour = "TempestShieldBuff" });
        SkillModHelpers.ApplyManagedBuff(Owner, player, "stackable", .001, stacks: 3);
        Assert.Equal(2, Game.ActiveTimedBuffs(player, 0).Count);
        Assert.Equal([0u, 0u], player.Area.Buffs.Get(player.Id, 60001, player.Id, tag: 1)!.List);
        Game.ClearTimedBuffsOnDeath(player);
        Assert.True(player.Area.Buffs.HasRow(player.Id, 60001));
        player.Clock.Start();
        await Task.Delay(20);
        await Game.SendTimedBuffs(player);
        Assert.False(player.Area.Buffs.HasRow(player.Id, 60001));
    }

    [Fact]
    public void Managed_buff_tracks_definition_wire_fields_refresh_removal_and_owner()
    {
        Program.Stats = new();
        BuffRows.RegisterOverlay(Owner, new(60000, "test", true, true, [42], 0, 3, false)
            { BuffVisualsKey = 825, CancelOnDeath = true });
        Assert.True(SkillModHelpers.ApplyManagedBuff(Owner, player, "test", 2, new Dictionary<uint, int> { [42] = 7 }, 5));
        var wire = player.Area.Buffs.Get(player.Id, 60000, player.Id)!;
        Assert.Equal<ushort?>(825, wire.Visual);
        Assert.Equal<ushort?>(3, wire.Stacks);
        Assert.Equal<ushort?>(0, wire.U82);
        Assert.Equal([7u], wire.Values);
        Assert.Equal(InstanceEntities.AddBuff(player.Id, 5, 60000, player.Id, 0, [7u], Buff.Seconds(2), null,
            825, null, false, null, 3, 0, null), wire.Add(player.Id, 5));
        Assert.True(SkillModHelpers.ApplyManagedBuff(Owner, player, "test", 4));
        Assert.Equal(Buff.Seconds(4), player.Area.Buffs.Get(player.Id, 60000, player.Id)!.U68);
        Assert.True(SkillModHelpers.RemoveManagedBuff(Owner, player, "test"));
        Assert.False(player.Area.Buffs.HasRow(player.Id, 60000));
        SkillModHelpers.ApplyManagedBuff(Owner, player, "test", 4);
        Game.ClearTimedBuffsOnDeath(player);
        Assert.False(player.Area.Buffs.HasRow(player.Id, 60000));
        SkillModHelpers.ApplyManagedBuff(Owner, player, "test", 4);
        Unload();
        Assert.False(player.Area.Buffs.HasRow(player.Id, 60000));
    }

    [Fact]
    public void Returning_gem_recovers_from_an_occupied_special_tab_and_persists()
    {
        Load();
        var catalog = Program.Items;
        var gem = new ItemCatalog.BaseType(111, "TestGem", "TestGem", 111, 1, 1, 1, ["Base", "SkillGem"], 0);
        var original = CharacterSaves.ToSaved(ItemCatalog.Create(gem) with { Quality = 16, GemExperience = 70 });
        var other = CharacterSaves.ToSaved(ItemCatalog.Create(catalog.ById("Nova")!));
        Saves.PutStash(name, new([new("Gem", 18, 0, 0, 0, []), new("1", 0, 0, 0, 0, [])]));
        Saves.PutStashTab(name, 0, [new(12, 0, 0, other), CharacterSaves.PendingGem(new(14, 0, 0, original))]);
        using var handle = catalog.Register(Owner, gem);
        for (int i = 0; i < 2; i++)
        {
            var stash = AccountStash.For(name, catalog);
            var back = stash.Find(14)!.Value;
            Assert.Equal(70, back.Item.Item.GemExperience);
            Assert.Equal(16, back.Item.Item.Quality);
            Assert.True(back.Tab != 0 || back.Item.X != 0 || back.Item.Y != 0);
            Assert.NotNull(stash.Find(12));
            if (i == 1) Assert.NotNull(stash.RemoveTab(0));
            AccountStash.Forget(name);
        }
    }

    [Fact]
    public void Full_stash_retries_recovery_after_its_original_tab_is_removed()
    {
        Load();
        var catalog = Program.Items;
        var gem = new ItemCatalog.BaseType(111, "TestGem", "TestGem", 111, 1, 1, 1, ["Base", "SkillGem"], 0);
        using var handle = catalog.Register(Owner, gem);
        var pending = CharacterSaves.PendingGem(new(5000, 0, 0,
            CharacterSaves.ToSaved(ItemCatalog.Create(gem) with { Quality = 14 })));
        var other = CharacterSaves.ToSaved(ItemCatalog.Create(catalog.ById("Nova")!));
        var tabs = Enumerable.Range(1, 4).Select(i => new AccountStash.SavedTab(i.ToString(), 0, 0, 0, 0, [])).ToList();
        Saves.PutStash(name, new(tabs));
        for (int tab = 0; tab < 4; tab++)
        {
            var items = Enumerable.Range(0, 144).Select(i => new CharacterSaves.SavedPlacement(
                (uint)(1 + tab * 144 + i), (byte)(i % 12), (byte)(i / 12), other)).ToList();
            if (tab == 0) items.Add(pending);
            Saves.PutStashTab(name, tab, items);
        }
        var full = AccountStash.For(name, catalog);
        Assert.Null(full.Find(5000));
        Assert.Equal(144, full.RemoveTab(0));
        Assert.NotNull(full.Take(1, 145));
        AccountStash.Forget(name);
        var restored = AccountStash.For(name, catalog).Find(5000)!.Value;
        Assert.Equal(1, restored.Tab);
        Assert.Equal(14, restored.Item.Item.Quality);
    }

    [Fact]
    public void Wire_overrides_cannot_steal_a_placement_or_another_override()
    {
        Load();
        var allocator = new GemSkillIds();
        var pool = Game.GemSkillIdPool;
        var owners = Enum.GetValues<GemSkillIds.SourceKind>().Select((kind, i) =>
            new GemSkillIds.Gem((uint)i, 0, i, kind) { GrantKey = kind.ToString() }).ToArray();
        var ids = allocator.Assign(owners, pool);
        var extra = new GemSkillIds.Gem(0, 0, 0, GemSkillIds.SourceKind.ModGrant) { GrantKey = "other" };
        foreach (ushort id in ids.Select(id => id!.Value).Concat(new ushort[] { 0, 0x102, 0x148, 0x266, 0x4000, 0x8300 }))
        {
            var result = allocator.Assign([extra, .. owners], pool, new Dictionary<GemSkillIds.Gem, ushort> { [extra] = id });
            Assert.Null(result[0]);
            Assert.Equal(ids, result.Skip(1));
        }
        var second = extra with { GrantKey = "second" };
        var collision = allocator.Assign([extra, second], pool,
            new Dictionary<GemSkillIds.Gem, ushort> { [extra] = pool[8], [second] = pool[8] });
        Assert.Equal(pool[8], collision[0]);
        Assert.Null(collision[1]);
    }

    [Fact]
    public void Reload_keeps_wire_ids_without_reusing_revoked_lifetimes_or_reserving_unloaded_ids()
    {
        Load();
        var allocator = new GemSkillIds();
        ushort[] pool = [0x103, 0x104];
        var store = new GemSourceLifetimes.SourceStore();
        GemSkillIds.Gem? last = null;
        for (int i = 0; i < 24; i++)
        {
            using var subscription = GameEvents.RegisterSkillGrants(Owner, _ => [new(Owner, "one", "Nova"), new(Owner, "two", "NovaAlt")]);
            var grants = GameEvents.ResolveSkillGrants(player, Program.Skills);
            var keys = Game.PlayerSkillSourcesAt(name, [], null, player.LeagueModule!, [], [], grants).Select(s => s.Identity).ToArray();
            if (last is { } previous)
            {
                Assert.Equal(previous, keys[1]);
                Assert.NotEqual(previous.GrantRegistration, keys[1].GrantRegistration);
            }
            Assert.Equal(pool, allocator.Assign(keys, pool).Select(id => id!.Value));
            var marker = store.Capture(keys[1])!;
            var lifetime = player.GemSourceLifetimes.Capture(keys[1], marker);
            Assert.True(player.GemSourceLifetimes.IsCurrent(lifetime));
            if (i % 3 == 0) allocator.Assign([], pool);
            subscription.Dispose();
            Assert.True(marker.Retired);
            Assert.Null(player.GemSourceLifetimes.Current(keys[1]));
            Assert.False(player.GemSourceLifetimes.IsCurrent(lifetime));
            if (i % 2 == 0) allocator.Assign([], pool);
            last = keys[1];
        }
        allocator.Assign([], pool);
        using (GameEvents.RegisterSkillGrants(Owner, _ => [new(Owner, "temp", "Nova")]))
        {
            var grants = GameEvents.ResolveSkillGrants(player, Program.Skills);
            var key = Assert.Single(Game.PlayerSkillSourcesAt(name, [], null, player.LeagueModule!, [], [], grants)).Identity;
            allocator.Assign([key], pool);
            allocator.Assign([], pool); // The condition ended before the subscription was disposed.
        }
        Assert.Equal(pool, allocator.Assign([new(1, 0, 4), new(2, 0, 5)], pool).Select(id => id!.Value));
    }

    [Fact]
    public void Providers_publish_atomically_and_require_an_owner()
    {
        Load();
        Assert.Throws<ArgumentException>(() => new ModSkillGrant(" ", "key", "Nova"));
        Assert.Throws<ArgumentException>(() => GameHooks.RegisterSkillHandler(" ", "Nova", _ => { }));
        Assert.Throws<ArgumentException>(() => AnimationContacts.RegisterClipContacts(" ", "rig", "clip", new(1, [1])));
        Assert.Throws<ArgumentException>(() => GemSources.RegisterReward(" ", 0, new(1, 1, 1, 1, [])));
        Assert.Throws<ArgumentException>(() => GemVendorStock.Register(" ", new("Nessa", "Nova", "flag", 1, 1)));
        using var bad = GameEvents.RegisterSkillGrants(Owner, _ => [new(Owner, "partial", "Nova"), null!]);
        using var good = GameEvents.RegisterSkillGrants(Owner, _ => [new(Owner, "good", "Nova")]);
        Assert.Equal("good", Assert.Single(GameEvents.ResolveSkillGrants(player, Program.Skills)).SourceKey);
    }

    [Fact]
    public void Managed_row_and_wire_tags_are_isolated_by_owner_and_stack_count_is_bounded()
    {
        Program.Stats = new();
        const string other = "other/owner";
        try
        {
            BuffRows.RegisterOverlay(Owner, new(60002, "multi", false, false, [42], 1, 0, false));
            Assert.True(SkillModHelpers.ApplyManagedBuff(Owner, player, "multi", 5, stacks: ushort.MaxValue));
            Assert.Equal(256, Game.ActiveTimedBuffs(player, 0).Count);
            Assert.True(SkillModHelpers.ApplyManagedBuff(other, player, "multi", 5, stacks: 2));
            Assert.Equal(258, Game.ActiveTimedBuffs(player, 0).Count);
            Assert.True(SkillModHelpers.RemoveManagedBuff(Owner, player, "multi"));
            Assert.Equal(2, Game.ActiveTimedBuffs(player, 0).Count);
            Assert.True(player.Area.Buffs.Has(player.Id, 60002, player.Id, tag: 257));
            Assert.False(player.Area.Buffs.Has(player.Id, 60002, player.Id, tag: 1));
        }
        finally { GameEventOwners.Release(other, GameEventOwners.ModuleRank); }
    }

    [Fact]
    public void Overlay_rejects_invalid_names_empty_actions_and_conflicting_events()
    {
        foreach (string rig in new[]
        {
            """{"clips":{"c":{"lengthMs":10,"contactsMs":[1],"events":{" ":[2]}}}}""",
            """{"clips":{"c":{"lengthMs":10,"contactsMs":[1],"events":{"contact":[2]}}}}""",
            """{"clips":{"c":{"lengthMs":10,"contactsMs":[1],"cancelMs":1,"events":{"lock_cancelling":[2]}}}}""",
            """{"views":{" ":{"source":"c"}}}""",
            """{"actions":{"stance":{"cast":[]}}}""",
        })
            Assert.Throws<InvalidDataException>(() => AnimationContacts.ReadOverlay(
                "{\"schemaVersion\":1,\"rigs\":{\"rig\":" + rig + "}}"));
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(temp.FullName, "content-row-map.json"), """{"schemaVersion":1,"tables":{}}""");
            Directory.CreateDirectory(Path.Combine(temp.FullName, "ANIMATION-CONTACTS.JSON"));
            Assert.Throws<InvalidDataException>(() => MergedContentLoader.Load(temp.FullName));
            Directory.Delete(Path.Combine(temp.FullName, "ANIMATION-CONTACTS.JSON"));
            File.WriteAllText(Path.Combine(temp.FullName, "animation-contacts.json"),
                """{"schemaVersion":1,"rigs":{"rig":{"clips":{"c":{"lengthMs":10,"contactsMs":[4]}}}}}""");
            if (!OperatingSystem.IsWindows())
                File.WriteAllText(Path.Combine(temp.FullName, "ANIMATION-CONTACTS.JSON"), "not json");
            Assert.Equal(4, MergedContentLoader.Load(temp.FullName)!.Animations!.Rigs["rig"].Clips!["c"].ContactsMs[0]);
        }
        finally { temp.Delete(true); }
    }
}
