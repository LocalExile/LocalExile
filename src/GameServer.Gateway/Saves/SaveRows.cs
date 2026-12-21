using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;
using Microsoft.Data.Sqlite;
using static CharacterSaves;

/// <summary>
/// Character saves and stashes as rows of the save tables (sql/updates/.../relational_saves.sql): character_saves and its
/// character_* tables, stash_saves with stash_tab_headers and stash_module_data, and items with item_mods for every saved
/// item. A save is written whole in one transaction (its items only when they changed since this process last wrote
/// them) and read back into the same records the Gateway used as JSON. <see cref="Migrate"/> moves the JSON saves from
/// before the tables.
/// </summary>
public static class SaveRows
{
    static readonly JsonSerializerOptions Json = CharacterSaves.Opts;
    static readonly JsonSerializerOptions ItemFingerprintJson = new(Json) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    // ---------------------------------------------------------------- characters

    /// <summary>A character's save (not a deleted one's), or null when it has none.</summary>
    public static Save? LoadCharacter(SaveDatabase db, string name) => db.Read(() =>
        CharacterId(db, name) is { } id ? ReadCharacter(db, id) : null);

    /// <summary>Writes a character's save, replacing what was there.</summary>
    public static void WriteCharacter(SaveDatabase db, string name, Save save) => db.Atomically(() =>
    {
        long id = CharacterId(db, name) ?? Insert(db, "INSERT INTO character_saves (name, has_inventories) VALUES ($name, 0) RETURNING id", ("$name", name));
        var cache = CacheFor(db);
        WriteCharacterRow(db, cache, id, save);
    });

    /// <summary>Updates only a character's inventories and start weapon (plus any unsaved experience), leaving every
    /// other column, child table and unchanged inventory row untouched. Returns false when the character has no save row yet.</summary>
    public static bool WriteCharacterInventories(SaveDatabase db, string name,
        Dictionary<byte, List<SavedPlacement>> inventories, SavedItem? startWeapon, uint? unsavedExperience) => db.Atomically(() =>
    {
        if (CharacterId(db, name) is not { } id) return false;
        var cache = CacheFor(db);
        if (unsavedExperience is { } xp)
            Run(db, "UPDATE character_saves SET has_inventories = 1, experience = $xp WHERE id = $id", ("$id", id), ("$xp", (long)xp));
        else
            Run(db, "UPDATE character_saves SET has_inventories = 1 WHERE id = $id AND has_inventories = 0", ("$id", id));
        WriteCharacterInventoryItems(db, cache, id, inventories);
        WriteCharacterNullInventoryRole(db, cache, id, "start_weapon", startWeapon);
        return true;
    });

    static void ConfigureUpdateCharacterExp(SqliteCommand cmd)
    {
        cmd.Parameters.Add("$xp", SqliteType.Integer);
        cmd.Parameters.Add("$name", SqliteType.Text);
    }

    static void ConfigureNameParam(SqliteCommand cmd) => cmd.Parameters.Add("$name", SqliteType.Text);
    static void ConfigureIdParam(SqliteCommand cmd) => cmd.Parameters.Add("$id", SqliteType.Integer);
    static void ConfigureAccountParam(SqliteCommand cmd) => cmd.Parameters.Add("$a", SqliteType.Text);

    static void ConfigureUpdateStashGold(SqliteCommand cmd)
    {
        cmd.Parameters.Add("$g", SqliteType.Integer);
        cmd.Parameters.Add("$a", SqliteType.Text);
    }

    /// <summary>Updates only a character's experience column. Returns false when the character has no save row.</summary>
    public static bool WriteCharacterExperience(SaveDatabase db, string name, uint experience) => db.Atomically(() =>
    {
        using var h = db.PreparedCommand(UpdateCharacterExpSql, ConfigureUpdateCharacterExp);
        try
        {
            var c = h.Command;
            c.Parameters[0].Value = BoxLong(experience);
            c.Parameters[1].Value = name;
            return c.ExecuteNonQuery() > 0;
        }
        catch { h.Discard(); throw; }
    });

    /// <summary>Whether the character has a save (not a deleted one) and the experience it holds, from its row alone: the
    /// same row and value <see cref="LoadCharacter"/> gives, without its items, mods and lists.</summary>
    public static (bool Saved, uint? Experience) CharacterExperience(SaveDatabase db, string name) => db.Read(() =>
    {
        using var h = db.PreparedCommand(SelectCharacterExpSql, ConfigureNameParam);
        try
        {
            h.Command.Parameters[0].Value = name;
            using var r = h.Command.ExecuteReader();
            return r.Read() ? (true, (uint?)OptLong(r, 0, "experience")) : (false, null);
        }
        catch { h.Discard(); throw; }
    });

    static long? CharacterId(SaveDatabase db, string name)
    {
        using var h = db.PreparedCommand(SelectCharacterIdSql, ConfigureNameParam);
        try
        {
            h.Command.Parameters[0].Value = name;
            return h.Command.ExecuteScalar() is long id ? id : null;
        }
        catch { h.Discard(); throw; }
    }

    const string SelectCharacterIdSql = "SELECT id FROM character_saves WHERE name = $name AND deleted_utc IS NULL";
    const string SelectCharacterExpSql = "SELECT experience FROM character_saves WHERE name = $name AND deleted_utc IS NULL";
    const string UpdateCharacterExpSql = "UPDATE character_saves SET experience = $xp WHERE name = $name AND deleted_utc IS NULL";

    static readonly string[] CharacterColumns =
    [
        "has_inventories", "experience", "passives", "waypoints", "visited", "quest_flags", "extra_passive_points", "gold",
        "refund_points", "portal_cosmetic", "active_auras", "petrified_blood", "selected_hideout", "life", "mana",
        "vitals_character", "vitals_session", "vitals_retired", "cluster_passives", "sulphite", "atlas_passive_presets",
        "atlas_passive_points", "selected_atlas_layout", "quest_refunds_credited", "pantheon_major", "pantheon_minor",
        "attack_in_place_slots", "skill_bar_mask52", "stance", "descendancy", "descendancy_nodes", "unknown", "killed_varieties",
    ];

    static readonly string SelectCharacterSql = $"SELECT {string.Join(", ", CharacterColumns)} FROM character_saves WHERE id = $id";
    static readonly string UpdateCharacterSql =
        $"UPDATE character_saves SET {string.Join(", ", CharacterColumns.Select((c, i) => $"{c} = $p{i}"))} WHERE id = $id";

    static readonly string[] CharacterChildren =
    [
        "character_skill_bar", "character_masteries", "character_cosmetics", "character_skill_cosmetics",
        "character_hideout_placements", "character_monster_statues", "character_tattoos", "character_tattoo_keystones",
        "character_module_data", "character_tutorials", "character_ascendancies",
    ];

    static readonly SqliteType[] CharacterParameterTypes =
    [
        SqliteType.Integer, SqliteType.Integer, SqliteType.Text, SqliteType.Text, SqliteType.Text, SqliteType.Text,
        SqliteType.Integer, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer, SqliteType.Text, SqliteType.Integer,
        SqliteType.Text, SqliteType.Integer, SqliteType.Integer, SqliteType.Text, SqliteType.Text, SqliteType.Integer,
        SqliteType.Text, SqliteType.Integer, SqliteType.Text, SqliteType.Integer, SqliteType.Text, SqliteType.Text,
        SqliteType.Text, SqliteType.Text, SqliteType.Integer, SqliteType.Integer, SqliteType.Text, SqliteType.Integer,
        SqliteType.Text, SqliteType.Text, SqliteType.Text,
    ];

    static void ConfigureUpdateCharacter(SqliteCommand cmd)
    {
        cmd.Parameters.Add("$id", SqliteType.Integer);
        for (int i = 0; i < CharacterColumns.Length; i++)
            cmd.Parameters.Add($"$p{i}", CharacterParameterTypes[i]);
    }

    static void WriteCharacterRow(SaveDatabase db, DbWriteCache cache, long id, Save s)
    {
        using (var h = db.PreparedCommand(UpdateCharacterSql, ConfigureUpdateCharacter))
        {
            try
            {
                var p = h.Command.Parameters;
                p[0].Value = id;
                p[1].Value = BoxBool(s.Inventories is not null);
                p[2].Value = BoxOptLong(s.Experience);
                p[3].Value = BoxText(JsonOf(s.Passives));
                p[4].Value = BoxText(JsonOf(s.Waypoints));
                p[5].Value = BoxText(JsonOf(s.Visited));
                p[6].Value = BoxText(JsonOf(s.QuestFlags));
                p[7].Value = BoxOptLong(s.ExtraPassivePoints);
                p[8].Value = BoxOptLong(s.Gold);
                p[9].Value = BoxOptLong(s.RefundPoints);
                p[10].Value = BoxOptLong(s.PortalCosmetic);
                p[11].Value = BoxText(JsonOf(s.ActiveAuras));
                p[12].Value = BoxOptBool(s.PetrifiedBlood);
                p[13].Value = BoxText(s.SelectedHideout);
                p[14].Value = BoxOptLong(s.Life);
                p[15].Value = BoxOptLong(s.Mana);
                p[16].Value = BoxText(s.VitalsOwner?.CharacterId.ToString());
                p[17].Value = BoxText(s.VitalsOwner?.SessionId.ToString());
                p[18].Value = BoxOptBool(s.VitalsOwner?.Retired);
                p[19].Value = BoxText(JsonOf(s.ClusterPassives));
                p[20].Value = BoxOptLong(s.Sulphite);
                p[21].Value = BoxText(JsonOf(s.AtlasPassivePresets));
                p[22].Value = BoxOptLong(s.AtlasPassivePoints);
                p[23].Value = BoxText(s.SelectedAtlasLayout);
                p[24].Value = BoxText(JsonOf(s.QuestRefundsCredited));
                p[25].Value = BoxText(s.PantheonMajor);
                p[26].Value = BoxText(s.PantheonMinor);
                p[27].Value = BoxOptLong(s.AttackInPlaceSlots);
                p[28].Value = BoxOptLong(s.SkillBarMask52);
                p[29].Value = BoxText(s.Stance);
                p[30].Value = BoxOptLong(s.Descendancy);
                p[31].Value = BoxText(JsonOf(s.DescendancyNodes));
                p[32].Value = BoxText(JsonOf(s.Unknown));
                p[33].Value = BoxText(JsonOf(s.KilledVarieties));
                h.Command.ExecuteNonQuery();
            }
            catch { h.Discard(); throw; }
        }
        foreach (string table in CharacterChildren) Run(db, $"DELETE FROM {table} WHERE save = $id", ("$id", id));

        foreach (var (slot, skill) in s.SkillBar ?? [])
            Run(db, "INSERT INTO character_skill_bar (save, slot, skill) VALUES ($s, $k, $v)", ("$s", id), ("$k", (long)slot), ("$v", skill));
        foreach (var (node, effect) in s.MasteryEffects ?? [])
            Run(db, "INSERT INTO character_masteries (save, node, effect) VALUES ($s, $k, $v)", ("$s", id), ("$k", (long)node), ("$v", (long)effect));
        foreach (var (slot, c) in s.Cosmetics ?? [])
            Run(db, "INSERT INTO character_cosmetics (save, slot, record, option, hash) VALUES ($s, $k, $r, $o, $h)",
                ("$s", id), ("$k", (long)slot), ("$r", (long)c.Record), ("$o", (long)c.Option), ("$h", Value(c.Hash)));
        foreach (var (skill, c) in s.SkillCosmetics ?? [])
            Run(db, "INSERT INTO character_skill_cosmetics (save, skill, record, option, hash) VALUES ($s, $k, $r, $o, $h)",
                ("$s", id), ("$k", skill), ("$r", (long)c.Record), ("$o", (long)c.Option), ("$h", Value(c.Hash)));
        foreach (var (area, placements) in s.HideoutPlacements ?? [])
            foreach (var (key, p) in placements)
                Run(db, "INSERT INTO character_hideout_placements (save, area, key, x, y, rotation) VALUES ($s, $a, $k, $x, $y, $r)",
                    ("$s", id), ("$a", area), ("$k", key), ("$x", (long)p.X), ("$y", (long)p.Y), ("$r", (double)p.Rotation));
        foreach (var (area, statues) in s.MonsterStatues ?? [])
            for (int i = 0; i < statues.Count; i++)
            {
                var m = statues[i];
                Run(db, "INSERT INTO character_monster_statues (save, area, ord, x, y, rotation, monster, scale, variation) " +
                        "VALUES ($s, $a, $o, $x, $y, $r, $m, $c, $v)", ("$s", id), ("$a", area), ("$o", (long)i), ("$x", (long)m.X),
                    ("$y", (long)m.Y), ("$r", (double)m.Rotation), ("$m", (long)m.MonsterHash16), ("$c", (long)m.Scale), ("$v", (long)m.Variation));
            }
        foreach (var (node, tattoo) in s.Tattoos ?? [])
            Run(db, "INSERT INTO character_tattoos (save, node, tattoo) VALUES ($s, $k, $v)", ("$s", id), ("$k", (long)node), ("$v", tattoo));
        foreach (var (node, keystone) in s.TattooKeystones ?? [])
            Run(db, "INSERT INTO character_tattoo_keystones (save, node, keystone) VALUES ($s, $k, $v)", ("$s", id), ("$k", (long)node), ("$v", (long)keystone));
        foreach (var (key, value) in s.ModuleData ?? [])
            Run(db, "INSERT INTO character_module_data (save, key, value) VALUES ($s, $k, $v)", ("$s", id), ("$k", key), ("$v", value));
        if (s.Tutorial is { } t)
            Run(db, "INSERT INTO character_tutorials (save, tutorial_id, talked, zombie_killed, chest_opened, skill_claimed, support_claimed, " +
                    "weapon_prompt_heard, wake_up_shown) VALUES ($s, $id, $a, $b, $c, $d, $e, $f, $g)", ("$s", id), ("$id", Value(t.Id)),
                ("$a", Value(t.Talked)), ("$b", Value(t.ZombieKilled)), ("$c", Value(t.ChestOpened)), ("$d", Value(t.SkillClaimed)),
                ("$e", Value(t.SupportClaimed)), ("$f", Value(t.WeaponPromptHeard)), ("$g", Value(t.WakeUpShown)));
        if (s.MainAscendancy is { } a)
            Run(db, "INSERT INTO character_ascendancies (save, family, ascendancy, revision, selection_unknown, nodes, awards, unknown) " +
                    "VALUES ($s, $f, $a, $r, $su, $n, $w, $u)", ("$s", id),
                ("$f", Value(a.Selection is { } f ? f.Family.Name() : null)),
                ("$a", Value(a.Selection?.Id)), ("$r", Value(a.Selection?.Revision)), ("$su", Value(JsonOf(a.Selection?.Unknown))),
                ("$n", Value(JsonOf(a.Nodes))), ("$w", Value(JsonOf(a.Awards))), ("$u", Value(JsonOf(a.Unknown))));

        // The items: partitioned by inventory row so moving an item in one bag never rewrites unchanged worn gear.
        WriteCharacterInventoryItems(db, cache, id, s.Inventories);
        WriteCharacterNullInventoryRole(db, cache, id, "start_weapon", s.StartWeapon);
        WriteCharacterNullInventoryRole(db, cache, id, "tutorial_skill", s.Tutorial?.SkillGem);
        WriteCharacterNullInventoryRole(db, cache, id, "tutorial_support", s.Tutorial?.SupportGem);
    }

    static Save ReadCharacter(SaveDatabase db, long id)
    {
        Row row;
        using (var h = db.PreparedCommand(SelectCharacterSql, ConfigureIdParam))
        {
            try
            {
                h.Command.Parameters[0].Value = id;
                using var r = h.Command.ExecuteReader();
                if (!r.Read()) throw new InvalidOperationException($"character save {id} is gone");
                row = new Row(r);
            }
            catch { h.Discard(); throw; }
        }
        var items = ReadItems(db, Owner.Character, id, null);
        var placed = items.Where(i => i.Role == "placed").ToLookup(i => (byte)i.Inventory!.Value);
        Dictionary<byte, List<SavedPlacement>>? inventories = row.Bool("has_inventories") == true
            ? Rows(db, "SELECT inventory FROM character_inventories WHERE save = $s ORDER BY inventory", id)
                .ToDictionary(x => (byte)x.Long("inventory")!.Value, x => placed[(byte)x.Long("inventory")!.Value]
                    .Select(i => new SavedPlacement(i.Placement, i.X, i.Y, i.Item)).ToList())
            : null;
        var tutorial = Rows(db, "SELECT * FROM character_tutorials WHERE save = $s", id).Select(t => new OpeningTutorial(
            Single(items, "tutorial_skill"), Single(items, "tutorial_support"), t.Bool("talked")!.Value, t.Bool("zombie_killed")!.Value,
            t.Bool("chest_opened")!.Value, t.Bool("skill_claimed")!.Value, t.Bool("support_claimed")!.Value, t.Text("tutorial_id"),
            t.Bool("weapon_prompt_heard")!.Value, t.Bool("wake_up_shown")!.Value)).FirstOrDefault();
        var ascendancy = Rows(db, "SELECT * FROM character_ascendancies WHERE save = $s", id).Select(a => new AscendancyProgress(
            a.Text("family") is { } family ? new AscendancyIdentity(AscendancyFamilies.Named(family),
                a.Text("ascendancy")!, a.Text("revision")!) { Unknown = a.Json<Dictionary<string, JsonElement>>("selection_unknown") } : null,
            a.Json<List<ushort>>("nodes"), a.Json<List<string>>("awards")) { Unknown = a.Json<Dictionary<string, JsonElement>>("unknown") }).FirstOrDefault();
        var hideouts = Rows(db, "SELECT * FROM character_hideout_placements WHERE save = $s ORDER BY area, key", id)
            .GroupBy(p => p.Text("area")!).ToDictionary(g => g.Key, g => g.ToDictionary(p => p.Text("key")!,
                p => new HideoutPlacement((int)p.Long("x")!.Value, (int)p.Long("y")!.Value, (float)p.Real("rotation")!.Value)));
        var statues = Rows(db, "SELECT * FROM character_monster_statues WHERE save = $s ORDER BY area, ord", id)
            .GroupBy(m => m.Text("area")!).ToDictionary(g => g.Key, g => g.Select(m => new SavedMonsterStatue((int)m.Long("x")!.Value,
                (int)m.Long("y")!.Value, (float)m.Real("rotation")!.Value, (ushort)m.Long("monster")!.Value, (ushort)m.Long("scale")!.Value,
                (byte)m.Long("variation")!.Value)).ToList());
        return new Save(inventories!,
            NullIfEmpty(Rows(db, "SELECT slot, skill FROM character_skill_bar WHERE save = $s ORDER BY slot", id)
                .ToDictionary(x => (int)x.Long("slot")!.Value, x => x.Text("skill")!)),
            (uint?)row.Long("experience"), row.Json<List<ushort>>("passives"), row.Json<List<string>>("waypoints"),
            row.Json<List<string>>("visited"), row.Json<List<string>>("quest_flags"), (ushort?)row.Long("extra_passive_points"),
            NullIfEmpty(Rows(db, "SELECT node, effect FROM character_masteries WHERE save = $s ORDER BY node", id)
                .ToDictionary(x => (ushort)x.Long("node")!.Value, x => (ushort)x.Long("effect")!.Value)),
            (uint?)row.Long("gold"), (ushort?)row.Long("refund_points"), Single(items, "start_weapon", required: false),
            (ushort?)row.Long("portal_cosmetic"),
            NullIfEmpty(Rows(db, "SELECT * FROM character_cosmetics WHERE save = $s ORDER BY slot", id)
                .ToDictionary(x => (byte)x.Long("slot")!.Value, Cosmetic)),
            NullIfEmpty(Rows(db, "SELECT * FROM character_skill_cosmetics WHERE save = $s ORDER BY skill", id)
                .ToDictionary(x => x.Text("skill")!, Cosmetic)),
            row.Json<List<string>>("active_auras"), row.Bool("petrified_blood"), row.Text("selected_hideout"), tutorial, ascendancy,
            (byte?)row.Long("descendancy"), row.Json<List<ushort>>("descendancy_nodes"),
            NullIfEmpty(hideouts), NullIfEmpty(statues), (uint?)row.Long("life"), (uint?)row.Long("mana"),
            row.Text("vitals_character") is { } owner ? new VitalsSession(Guid.Parse(owner), Guid.Parse(row.Text("vitals_session")!),
                row.Bool("vitals_retired") == true) : null,
            row.Json<List<ushort>>("cluster_passives"), (ushort?)row.Long("sulphite"),
            NullIfEmpty(Rows(db, "SELECT node, tattoo FROM character_tattoos WHERE save = $s ORDER BY node", id)
                .ToDictionary(x => (ushort)x.Long("node")!.Value, x => x.Text("tattoo")!)),
            NullIfEmpty(Rows(db, "SELECT node, keystone FROM character_tattoo_keystones WHERE save = $s ORDER BY node", id)
                .ToDictionary(x => (ushort)x.Long("node")!.Value, x => (ushort)x.Long("keystone")!.Value)),
            row.Json<List<List<ushort>>>("atlas_passive_presets"), (ushort?)row.Long("atlas_passive_points"), row.Text("selected_atlas_layout"),
            NullIfEmpty(Rows(db, "SELECT key, value FROM character_module_data WHERE save = $s ORDER BY key", id)
                .ToDictionary(x => x.Text("key")!, x => x.Text("value")!)),
            row.Json<List<string>>("quest_refunds_credited"), row.Text("pantheon_major"), row.Text("pantheon_minor"),
            (ushort?)row.Long("attack_in_place_slots"), (ushort?)row.Long("skill_bar_mask52"), row.Text("stance"))
        {
            KilledVarieties = row.Json<List<string>>("killed_varieties"),
            Unknown = row.Json<Dictionary<string, JsonElement>>("unknown"),
        };
    }

    static SavedCosmetic Cosmetic(Row x) => new((uint)x.Long("record")!.Value, (byte)x.Long("option")!.Value, (uint?)x.Long("hash"));

    static SavedItem Single(List<ItemRow> items, string role) => Single(items, role, required: true)!;

    static SavedItem? Single(List<ItemRow> items, string role, bool required) =>
        items.FirstOrDefault(i => i.Role == role)?.Item
        ?? (required ? throw new InvalidDataException($"the save has no {role} item") : null);

    // ---------------------------------------------------------------- stashes

    /// <summary>A stash's header (its tabs without their items), or null when it has none.</summary>
    public static AccountStash.Save? LoadStash(SaveDatabase db, string account) => db.Read(() =>
    {
        Row row;
        using (var h = db.PreparedCommand(SelectStashSql, ConfigureAccountParam))
        {
            try
            {
                h.Command.Parameters[0].Value = account;
                using var r = h.Command.ExecuteReader();
                if (!r.Read()) return null;
                row = new Row(r);
            }
            catch { h.Discard(); throw; }
        }
        long id = row.Long("id")!.Value;
        var tabs = Rows(db, "SELECT * FROM stash_tab_headers WHERE stash = $s ORDER BY tab", id).Select(t => new AccountStash.SavedTab(
            t.Text("name")!, (byte)t.Long("type")!.Value, (byte)t.Long("r")!.Value, (byte)t.Long("g")!.Value, (byte)t.Long("b")!.Value, [],
            (uint)t.Long("affinities")!.Value, (ushort?)t.Long("position"), (uint)t.Long("colour")!.Value,
            unchecked((ulong)t.Long("unique_category")!.Value), (ushort)t.Long("parent")!.Value, t.Long("hidden") is 1)).ToList();
        var moduleData = Rows(db, "SELECT key, value FROM stash_module_data WHERE stash = $s ORDER BY key", id)
            .ToDictionary(x => x.Text("key")!, x => x.Text("value")!);
        return new AccountStash.Save(tabs, (int)row.Long("last_tab")!.Value, (uint)row.Long("next_item_id")!.Value, (uint)row.Long("gold")!.Value,
            row.Json<JsonElement?>("delve"), moduleData, row.Json<List<int>>("league_quest_flags"))
        {
            Unknown = row.Json<Dictionary<string, JsonElement>>("unknown"),
        };
    });

    const string SelectStashSql = "SELECT id, last_tab, next_item_id, gold, delve, league_quest_flags, unknown FROM stash_saves WHERE account = $a";
    const string SelectStashIdSql = "SELECT id FROM stash_saves WHERE account = $a";
    const string UpdateStashGoldSql = "UPDATE stash_saves SET gold = $g WHERE account = $a";

    internal static bool WriteStashGold(SaveDatabase db, string account, uint gold)
    {
        using var h = db.PreparedCommand(UpdateStashGoldSql, ConfigureUpdateStashGold);
        try
        {
            h.Command.Parameters[0].Value = BoxLong(gold);
            h.Command.Parameters[1].Value = account;
            return h.Command.ExecuteNonQuery() != 0;
        }
        catch { h.Discard(); throw; }
    }

    /// <summary>Writes a stash's header (its tabs' items are <see cref="WriteStashTab"/>'s), creating the stash.</summary>
    public static void WriteStash(SaveDatabase db, string account, AccountStash.Save header) => db.Atomically(() =>
    {
        InvalidateStashPrefetch(db, account);
        long id = StashId(db, account) ?? Insert(db, "INSERT INTO stash_saves (account, last_tab, next_item_id, gold) VALUES ($a, 0, 0, 0) RETURNING id",
            ("$a", account));
        var cache = CacheFor(db);
        Run(db, "UPDATE stash_saves SET last_tab = $l, next_item_id = $n, gold = $g, delve = $d, league_quest_flags = $q, unknown = $u WHERE id = $id",
            ("$id", id), ("$l", (long)header.LastTab), ("$n", (long)header.NextItemId), ("$g", (long)header.Gold),
            ("$d", Value(header.Delve is { } delve ? delve.GetRawText() : null)), ("$q", Value(JsonOf(header.LeagueQuestFlags))),
            ("$u", Value(JsonOf(header.Unknown))));

        string tabsFingerprint = StashTabsFingerprint(header.Tabs);
        if (!cache.StashHeaders.TryGetValue(id, out string? prevTabs) || prevTabs != tabsFingerprint)
        {
            db.OnRollback(() => cache.StashHeaders.Remove(id));
            Run(db, "DELETE FROM stash_tab_headers WHERE stash = $id", ("$id", id));
            if (header.Tabs.Count > 0)
            {
                using var insert = db.Command(
                    "INSERT INTO stash_tab_headers (stash, tab, name, type, r, g, b, affinities, position, colour, unique_category, parent, hidden) " +
                    "VALUES ($s, $t, $n, $ty, $r, $g, $b, $a, $p, $c, $u, $pa, $h)");
                var pS = insert.Parameters.Add("$s", SqliteType.Integer); pS.Value = id;
                var pT = insert.Parameters.Add("$t", SqliteType.Integer);
                var pN = insert.Parameters.Add("$n", SqliteType.Text);
                var pTy = insert.Parameters.Add("$ty", SqliteType.Integer);
                var pR = insert.Parameters.Add("$r", SqliteType.Integer);
                var pG = insert.Parameters.Add("$g", SqliteType.Integer);
                var pB = insert.Parameters.Add("$b", SqliteType.Integer);
                var pA = insert.Parameters.Add("$a", SqliteType.Integer);
                var pP = insert.Parameters.Add("$p", SqliteType.Integer);
                var pC = insert.Parameters.Add("$c", SqliteType.Integer);
                var pU = insert.Parameters.Add("$u", SqliteType.Integer);
                var pPa = insert.Parameters.Add("$pa", SqliteType.Integer);
                var pH = insert.Parameters.Add("$h", SqliteType.Integer);
                for (int i = 0; i < header.Tabs.Count; i++)
                {
                    var t = header.Tabs[i];
                    pT.Value = (long)i; pN.Value = t.Name; pTy.Value = (long)t.Type;
                    pR.Value = (long)t.R; pG.Value = (long)t.G; pB.Value = (long)t.B;
                    pA.Value = (long)t.Affinities; pP.Value = Value(t.Position);
                    pC.Value = (long)t.Colour; pU.Value = unchecked((long)t.UniqueCategory);
                    pPa.Value = (long)t.Parent; pH.Value = t.Hidden ? 1L : 0L;
                    insert.ExecuteNonQuery();
                }
            }
            cache.StashHeaders[id] = tabsFingerprint;
        }

        string moduleFingerprint = StringMapFingerprint(header.ModuleData);
        if (!cache.StashModuleData.TryGetValue(id, out string? prevMod) || prevMod != moduleFingerprint)
        {
            db.OnRollback(() => cache.StashModuleData.Remove(id));
            Run(db, "DELETE FROM stash_module_data WHERE stash = $id", ("$id", id));
            if (header.ModuleData is { Count: > 0 })
            {
                using var insert = db.Command("INSERT INTO stash_module_data (stash, key, value) VALUES ($s, $k, $v)");
                var pS = insert.Parameters.Add("$s", SqliteType.Integer); pS.Value = id;
                var pK = insert.Parameters.Add("$k", SqliteType.Text);
                var pV = insert.Parameters.Add("$v", SqliteType.Text);
                foreach (var (key, value) in header.ModuleData)
                {
                    pK.Value = key; pV.Value = value;
                    insert.ExecuteNonQuery();
                }
            }
            cache.StashModuleData[id] = moduleFingerprint;
        }
    });

    [ThreadStatic] static StashPrefetchScope? _stashPrefetch;

    sealed class StashPrefetchScope : IDisposable
    {
        public readonly SaveDatabase Db;
        public readonly string Account;
        public readonly int MaxTabCount;
        public readonly StashPrefetchScope? Previous;
        public bool Loaded;
        public bool Disabled;
        public (long Own, long Others)? Stamp;
        public Dictionary<int, List<SavedPlacement>>? Tabs;
        bool _disposed;

        public StashPrefetchScope(SaveDatabase db, string account, int maxTabCount)
        {
            Db = db;
            Account = account;
            MaxTabCount = maxTabCount;
            Previous = _stashPrefetch;
            _stashPrefetch = this;
        }

        public void Invalidate()
        {
            Loaded = false;
            Stamp = null;
            Tabs = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stashPrefetch = Previous;
        }
    }

    internal static IDisposable PrefetchStashTabs(SaveDatabase db, string account, int tabCount) =>
        new StashPrefetchScope(db, account, tabCount);

    static void InvalidateStashPrefetch(SaveDatabase db, string account)
    {
        for (var prefetch = _stashPrefetch; prefetch is not null; prefetch = prefetch.Previous)
            if (ReferenceEquals(prefetch.Db, db) && AsciiEqualsIgnoreCase(prefetch.Account, account))
                prefetch.Invalidate();
    }

    static bool AsciiEqualsIgnoreCase(string a, string b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            char ca = a[i], cb = b[i];
            if (ca == cb) continue;
            if (ca is >= 'A' and <= 'Z') ca = (char)(ca + ('a' - 'A'));
            if (cb is >= 'A' and <= 'Z') cb = (char)(cb + ('a' - 'A'));
            if (ca != cb) return false;
        }
        return true;
    }

    static Dictionary<int, List<SavedPlacement>>? LoadAllStashTabsLocked(SaveDatabase db, string account, int maxTabCount)
    {
        if (StashId(db, account) is not { } id) return null;
        var byTab = new Dictionary<int, List<SavedPlacement>>();
        if (maxTabCount <= 0) return byTab;
        var items = ReadItems(db, Owner.Stash, id, inventory: null, maxStashTabs: maxTabCount);
        for (int i = 0; i < items.Count; i++)
        {
            var row = items[i];
            if (row.Role != "placed" || row.Inventory is not { } inv) continue;
            int tab = (int)inv;
            if (!byTab.TryGetValue(tab, out var list)) byTab[tab] = list = [];
            list.Add(new SavedPlacement(row.Placement, row.X, row.Y, row.Item));
        }
        return byTab;
    }

    /// <summary>One stash tab's items (none for a tab with no items), or null when the stash has no row.</summary>
    public static List<SavedPlacement>? LoadStashTab(SaveDatabase db, string account, int tab) => db.Read(() =>
    {
        // Bypass prefetch inside active transactions so uncommitted/rolled-back writes never serve stale cached tabs.
        if (!db.InAtomic
            && _stashPrefetch is { Disabled: false } prefetch
            && tab >= 0 && tab < prefetch.MaxTabCount
            && ReferenceEquals(prefetch.Db, db)
            && AsciiEqualsIgnoreCase(prefetch.Account, account))
        {
            var stamp = db.Unchanged;
            if (prefetch.Loaded && (stamp is null || prefetch.Stamp != stamp))
                prefetch.Invalidate();
            if (!prefetch.Loaded && stamp is not null)
            {
                try
                {
                    prefetch.Tabs = LoadAllStashTabsLocked(db, account, prefetch.MaxTabCount);
                    prefetch.Loaded = true;
                    prefetch.Stamp = stamp;
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidCastException or FormatException or OverflowException or ArgumentException)
                {
                    // Fall back to single-tab reads so Saves.LoadStashTab attributes the exact failing tab index.
                    prefetch.Disabled = true;
                    prefetch.Invalidate();
                }
            }
            if (!prefetch.Disabled && prefetch.Loaded)
            {
                if (prefetch.Tabs is null) return null;
                return prefetch.Tabs.TryGetValue(tab, out var cached) ? [.. cached] : [];
            }
        }
        if (StashId(db, account) is not { } id) return null;
        var items = ReadItems(db, Owner.Stash, id, tab);
        var placed = new List<SavedPlacement>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var row = items[i];
            if (row.Role == "placed") placed.Add(new SavedPlacement(row.Placement, row.X, row.Y, row.Item));
        }
        return placed;
    });

    /// <summary>Writes one stash tab's items, replacing that tab's; the stash's header is written first.</summary>
    public static void WriteStashTab(SaveDatabase db, string account, int tab, List<SavedPlacement> items) => db.Atomically(() =>
    {
        InvalidateStashPrefetch(db, account);
        long id = StashId(db, account) ?? throw new InvalidOperationException($"stash of {account}: its header is not saved");
        var cache = CacheFor(db);
        WriteItemBucket(db, cache, Owner.Stash, id, tab, items);
    });

    static long? StashId(SaveDatabase db, string account)
    {
        using var h = db.PreparedCommand(SelectStashIdSql, ConfigureAccountParam);
        try
        {
            h.Command.Parameters[0].Value = account;
            return h.Command.ExecuteScalar() is long id ? id : null;
        }
        catch { h.Discard(); throw; }
    }

    // ---------------------------------------------------------------- items

    enum Owner { Character, Stash }

    sealed record ItemRow(long Id, string Role, long? Parent, int Ord, long? Inventory, uint Placement, byte X, byte Y, SavedItem Item);

    /// <summary>Per-database write fingerprints serialized under SaveDatabase's write lock. Cleared whenever SQLite's
    /// external data_version advances (another process/connection wrote) and invalidated per-entry on rollback.</summary>
    sealed class DbWriteCache
    {
        public long DataVersion = -1;
        public readonly Dictionary<(Owner, long, long), byte[]> Items = [];
        public readonly Dictionary<(long, string), string> NullRoleItems = [];
        public readonly Dictionary<long, HashSet<byte>> CharacterInventoryHeaderRows = [];
        public readonly Dictionary<long, HashSet<byte>> CharacterItemRows = [];
        public readonly Dictionary<long, string> StashHeaders = [];
        public readonly Dictionary<long, string> StashModuleData = [];

        public void Sync(SaveDatabase db)
        {
            long v = db.ExternalVersion;
            if (DataVersion == v) return;
            DataVersion = v;
            Items.Clear();
            NullRoleItems.Clear();
            CharacterInventoryHeaderRows.Clear();
            CharacterItemRows.Clear();
            StashHeaders.Clear();
            StashModuleData.Clear();
        }
    }

    static readonly ConditionalWeakTable<SaveDatabase, DbWriteCache> Caches = [];
    static readonly List<SavedPlacement> EmptyBucketItems = [];

    static DbWriteCache CacheFor(SaveDatabase db)
    {
        var cache = Caches.GetOrCreateValue(db);
        cache.Sync(db);
        return cache;
    }

    static string StashTabsFingerprint(List<AccountStash.SavedTab> tabs)
    {
        var sb = new System.Text.StringBuilder(tabs.Count * 40);
        sb.Append(tabs.Count).Append(':');
        for (int i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            sb.Append(t.Name.Length).Append(':').Append(t.Name).Append('|')
              .Append(t.Type).Append(',').Append(t.R).Append(',').Append(t.G).Append(',').Append(t.B).Append(',')
              .Append(t.Affinities).Append(',');
            if (t.Position is ushort pos) sb.Append(pos);
            sb.Append(',').Append(t.Colour).Append(',').Append(t.UniqueCategory).Append(',').Append(t.Parent).Append(',')
              .Append(t.Hidden ? '1' : '0').Append(';');
        }
        return sb.ToString();
    }

    static string StringMapFingerprint(Dictionary<string, string>? map)
    {
        if (map is null || map.Count == 0) return "";
        var sb = new System.Text.StringBuilder(map.Count * 32);
        foreach (var (k, v) in map.OrderBy(p => p.Key, StringComparer.Ordinal))
            sb.Append(k.Length).Append(':').Append(k).Append('=').Append(v.Length).Append(':').Append(v).Append(';');
        return sb.ToString();
    }

    static HashSet<byte> QueryByteColumn(SaveDatabase db, string sql, long id)
    {
        var set = new HashSet<byte>();
        using var c = db.Command(sql, ("$s", id));
        using var r = c.ExecuteReader();
        while (r.Read()) set.Add((byte)r.GetInt64(0));
        return set;
    }

    static void WriteCharacterInventoryItems(SaveDatabase db, DbWriteCache cache, long id, Dictionary<byte, List<SavedPlacement>>? inventories)
    {
        // Keep character_inventories rows in sync with inventories.Keys (diffing avoids touching unchanged rows).
        if (!cache.CharacterInventoryHeaderRows.TryGetValue(id, out var existingHeaders))
            cache.CharacterInventoryHeaderRows[id] = existingHeaders = QueryByteColumn(db, "SELECT inventory FROM character_inventories WHERE save = $s", id);
        var nextHeaders = inventories is null ? new HashSet<byte>() : new HashSet<byte>(inventories.Keys);
        if (!existingHeaders.SetEquals(nextHeaders))
        {
            db.OnRollback(() => cache.CharacterInventoryHeaderRows.Remove(id));
            foreach (byte removed in existingHeaders)
                if (!nextHeaders.Contains(removed))
                    Run(db, "DELETE FROM character_inventories WHERE save = $s AND inventory = $i", ("$s", id), ("$i", (long)removed));
            foreach (byte added in nextHeaders)
                if (!existingHeaders.Contains(added))
                    Run(db, "INSERT INTO character_inventories (save, inventory) VALUES ($s, $i)", ("$s", id), ("$i", (long)added));
            cache.CharacterInventoryHeaderRows[id] = nextHeaders;
        }

        // Partition items by inventory row so editing one bag only rewrites that bag's rows.
        if (!cache.CharacterItemRows.TryGetValue(id, out var existingItemRows))
            cache.CharacterItemRows[id] = existingItemRows = QueryByteColumn(db, "SELECT DISTINCT inventory FROM items WHERE character = $s AND inventory IS NOT NULL", id);
        var nextItemRows = new HashSet<byte>();
        foreach (byte row in existingItemRows)
            if (inventories is null || !inventories.TryGetValue(row, out var list) || list.Count == 0)
                WriteItemBucket(db, cache, Owner.Character, id, row, EmptyBucketItems);
        if (inventories is not null)
            foreach (var (row, list) in inventories)
            {
                if (list.Count == 0) continue;
                nextItemRows.Add(row);
                WriteItemBucket(db, cache, Owner.Character, id, row, list);
            }
        if (!existingItemRows.SetEquals(nextItemRows))
        {
            db.OnRollback(() => cache.CharacterItemRows.Remove(id));
            cache.CharacterItemRows[id] = nextItemRows;
        }
    }

    static void WriteCharacterNullInventoryRole(SaveDatabase db, DbWriteCache cache, long id, string role, SavedItem? item)
    {
        var key = (id, role);
        string json = item is null ? "" : JsonSerializer.Serialize(item, Json);
        if (cache.NullRoleItems.TryGetValue(key, out string? last) && last == json) return;

        var roots = new List<long>();
        using (var c = db.Command("SELECT id FROM items WHERE character = $o AND inventory IS NULL AND role = $role", ("$o", id), ("$role", role)))
        using (var r = c.ExecuteReader())
            while (r.Read()) roots.Add(r.GetInt64(0));

        if (roots.Count == 0 && item is null)
        {
            cache.NullRoleItems[key] = "";
            return;
        }

        db.OnRollback(() => cache.NullRoleItems.Remove(key));
        if (roots.Count > 0)
        {
            // Collect any socketed gems / original items nested under these root items.
            var allIds = new List<long>(roots);
            var frontier = roots;
            while (frontier.Count > 0)
            {
                var next = new List<long>();
                using var c = db.Command($"SELECT id FROM items WHERE parent IN ({string.Join(',', frontier)})");
                using var r = c.ExecuteReader();
                while (r.Read()) next.Add(r.GetInt64(0));
                allIds.AddRange(next);
                frontier = next;
            }
            string idList = string.Join(',', allIds);
            Run(db, $"DELETE FROM item_skin_transfers WHERE target IN ({idList})");
            Run(db, $"DELETE FROM item_mods WHERE item IN ({idList})");
            Run(db, $"DELETE FROM items WHERE id IN ({idList})");
        }
        if (item is not null)
            InsertItemTree(db, Owner.Character, id, [(null, role, 0, null, item)]);
        cache.NullRoleItems[key] = json;
    }

    const string DeleteCharBucketSkinsSql = "DELETE FROM item_skin_transfers WHERE target IN (SELECT id FROM items WHERE character = $o AND inventory = $i)";
    const string DeleteCharBucketModsSql = "DELETE FROM item_mods WHERE item IN (SELECT id FROM items WHERE character = $o AND inventory = $i)";
    const string DeleteCharBucketItemsSql = "DELETE FROM items WHERE character = $o AND inventory = $i";
    const string DeleteStashBucketSkinsSql = "DELETE FROM item_skin_transfers WHERE target IN (SELECT id FROM items WHERE stash = $o AND inventory = $i)";
    const string DeleteStashBucketModsSql = "DELETE FROM item_mods WHERE item IN (SELECT id FROM items WHERE stash = $o AND inventory = $i)";
    const string DeleteStashBucketItemsSql = "DELETE FROM items WHERE stash = $o AND inventory = $i";

    static void ConfigureOwnerInventory(SqliteCommand cmd)
    {
        cmd.Parameters.Add("$o", SqliteType.Integer);
        cmd.Parameters.Add("$i", SqliteType.Integer);
    }

    static void ConfigureOwnerOnly(SqliteCommand cmd) => cmd.Parameters.Add("$o", SqliteType.Integer);

    static void RunOwnerInventory(SaveDatabase db, string sql, long id, long inventory)
    {
        using var h = db.PreparedCommand(sql, ConfigureOwnerInventory);
        try
        {
            h.Command.Parameters[0].Value = id;
            h.Command.Parameters[1].Value = BoxLong(inventory);
            h.Command.ExecuteNonQuery();
        }
        catch { h.Discard(); throw; }
    }

    static void WriteItemBucket(SaveDatabase db, DbWriteCache cache, Owner owner, long id, long inventory,
        List<SavedPlacement> items)
    {
        // The owner and inventory are in the key. Within it, the ordered placements describe every saved field.
        var key = (owner, id, inventory);
        byte[] fingerprint = items.Count == 0 ? [] : JsonSerializer.SerializeToUtf8Bytes(items, ItemFingerprintJson);
        if (cache.Items.TryGetValue(key, out var last) && fingerprint.AsSpan().SequenceEqual(last)) return;
        db.OnRollback(() => cache.Items.Remove(key));

        if (owner == Owner.Character)
        {
            RunOwnerInventory(db, DeleteCharBucketSkinsSql, id, inventory);
            RunOwnerInventory(db, DeleteCharBucketModsSql, id, inventory);
            RunOwnerInventory(db, DeleteCharBucketItemsSql, id, inventory);
        }
        else
        {
            RunOwnerInventory(db, DeleteStashBucketSkinsSql, id, inventory);
            RunOwnerInventory(db, DeleteStashBucketModsSql, id, inventory);
            RunOwnerInventory(db, DeleteStashBucketItemsSql, id, inventory);
        }

        if (items.Count > 0)
        {
            var roots = new List<(long? Inventory, string Role, int Ord, SavedPlacement? Placement, SavedItem Item)>(items.Count);
            for (int i = 0; i < items.Count; i++)
                roots.Add((inventory, "placed", i, items[i], items[i].Item));
            InsertItemTree(db, owner, id, roots);
        }
        cache.Items[key] = fingerprint;
    }

    const string InsertModSql = "INSERT INTO item_mods (item, ord, mod, section, stat_values) VALUES ($item, $ord, $mod, $section, $values)";
    const string InsertSkinTransferSql = "INSERT INTO item_skin_transfers (target, source) VALUES ($target, $source)";

    static void ConfigureInsertItem(SqliteCommand cmd)
    {
        cmd.Parameters.Add("$o", SqliteType.Integer);
        cmd.Parameters.Add("$inv", SqliteType.Integer);
        cmd.Parameters.Add("$role", SqliteType.Text);
        cmd.Parameters.Add("$parent", SqliteType.Integer);
        cmd.Parameters.Add("$ord", SqliteType.Integer);
        cmd.Parameters.Add("$placement", SqliteType.Integer);
        cmd.Parameters.Add("$x", SqliteType.Integer);
        cmd.Parameters.Add("$y", SqliteType.Integer);
        for (int i = 0; i < ItemParameters.Length; i++)
            cmd.Parameters.Add(ItemParameters[i], ItemParameterTypes[i]);
    }

    static void ConfigureInsertMod(SqliteCommand cmd)
    {
        cmd.Parameters.Add("$item", SqliteType.Integer);
        cmd.Parameters.Add("$ord", SqliteType.Integer);
        cmd.Parameters.Add("$mod", SqliteType.Text);
        cmd.Parameters.Add("$section", SqliteType.Integer);
        cmd.Parameters.Add("$values", SqliteType.Text);
    }

    static void ConfigureInsertSkinTransfer(SqliteCommand cmd)
    {
        cmd.Parameters.Add("$target", SqliteType.Integer);
        cmd.Parameters.Add("$source", SqliteType.Text);
    }

    static string? FormatSockets(List<SavedSocket>? sockets)
    {
        if (sockets is null) return null;
        int count = sockets.Count;
        if (count == 0) return "[]";
        if (count <= 16)
        {
            // Worst case: 16 three-digit byte values + 15 commas + 2 brackets = 65 chars.
            Span<char> buf = stackalloc char[80];
            int pos = 0;
            buf[pos++] = '[';
            bool ok = true;
            for (int i = 0; i < count; i++)
            {
                if (i > 0) buf[pos++] = ',';
                if (!((byte)sockets[i].Colour).TryFormat(buf[pos..], out int written, provider: CultureInfo.InvariantCulture))
                {
                    ok = false;
                    break;
                }
                pos += written;
            }
            if (ok && pos < buf.Length)
            {
                buf[pos++] = ']';
                return new string(buf[..pos]);
            }
        }
        var colours = new List<SocketColour>(count);
        for (int i = 0; i < count; i++) colours.Add(sockets[i].Colour);
        return JsonSerializer.Serialize(colours, Json);
    }

    static string? FormatByteList(List<byte>? values)
    {
        if (values is null) return null;
        int count = values.Count;
        if (count == 0) return "[]";
        if (count <= 16)
        {
            // Worst case: 16 three-digit bytes + 15 commas + 2 brackets = 65 chars.
            Span<char> buf = stackalloc char[80];
            int pos = 0;
            buf[pos++] = '[';
            bool ok = true;
            for (int i = 0; i < count; i++)
            {
                if (i > 0) buf[pos++] = ',';
                if (!values[i].TryFormat(buf[pos..], out int written, provider: CultureInfo.InvariantCulture))
                {
                    ok = false;
                    break;
                }
                pos += written;
            }
            if (ok && pos < buf.Length)
            {
                buf[pos++] = ']';
                return new string(buf[..pos]);
            }
        }
        return JsonSerializer.Serialize(values, Json);
    }

    static string? FormatUIntList(List<uint>? values)
    {
        if (values is null) return null;
        int count = values.Count;
        if (count == 0) return "[]";
        if (count <= 5)
        {
            Span<char> buf = stackalloc char[64];
            int pos = 0;
            buf[pos++] = '[';
            bool ok = true;
            for (int i = 0; i < count; i++)
            {
                if (i > 0) buf[pos++] = ',';
                if (!values[i].TryFormat(buf[pos..], out int written, provider: CultureInfo.InvariantCulture))
                {
                    ok = false;
                    break;
                }
                pos += written;
            }
            if (ok && pos < buf.Length)
            {
                buf[pos++] = ']';
                return new string(buf[..pos]);
            }
        }
        return JsonSerializer.Serialize(values, Json);
    }

    static void InsertItemTree(SaveDatabase db, Owner owner, long id,
        IReadOnlyList<(long? Inventory, string Role, int Ord, SavedPlacement? Placement, SavedItem Item)> items)
    {
        using var insertHandle = db.PreparedCommand(owner == Owner.Character ? InsertCharacterItem : InsertStashItem, ConfigureInsertItem);
        using var modHandle = db.PreparedCommand(InsertModSql, ConfigureInsertMod);
        try
        {
            var insert = insertHandle.Command;
            var ip = insert.Parameters;
            var mod = modHandle.Command;
            var mp = mod.Parameters;

            long Add(long? inv, string role, long? parent, int ord, SavedPlacement? placement, SavedItem item)
            {
                ip[0].Value = id;
                ip[1].Value = BoxOptLong(inv);
                ip[2].Value = role;
                ip[3].Value = BoxOptLong(parent);
                ip[4].Value = BoxLong(ord);
                ip[5].Value = placement is { } pl ? BoxLong(pl.Id) : DBNull.Value;
                ip[6].Value = placement is { } plx ? BoxLong(plx.X) : DBNull.Value;
                ip[7].Value = placement is { } ply ? BoxLong(ply.Y) : DBNull.Value;

                ip[8].Value = BoxLong(item.Type);
                ip[9].Value = BoxLong(item.ItemLevel);
                ip[10].Value = BoxLong(item.Quality);
                ip[11].Value = BoxLong(item.Charges);
                ip[12].Value = BoxLong(item.StackSize);
                ip[13].Value = BoxText(FormatSockets(item.Sockets));
                ip[14].Value = BoxText(FormatByteList(item.Links));
                ip[15].Value = BoxLong(item.GemExperience);
                ip[16].Value = BoxLong((long)item.Rarity);
                ip[17].Value = BoxBool(item.Identified);
                ip[18].Value = BoxBool(item.Mods is not null);
                ip[19].Value = BoxText(FormatUIntList(item.Name));
                ip[20].Value = BoxLong(item.GemVariant);
                ip[21].Value = BoxBool(item.Corrupted);
                ip[22].Value = BoxLong(item.Fractured);
                ip[23].Value = BoxBool(item.Mirrored);
                ip[24].Value = BoxLong(item.GemFlags);
                ip[25].Value = BoxOptLong(item.Visual);
                ip[26].Value = BoxLong(item.DefenceBaseRoll);
                ip[27].Value = BoxLong((long)item.Influences);
                ip[28].Value = BoxBool(item.Split);
                ip[29].Value = BoxBool(item.Synthesised);
                ip[30].Value = BoxBool(item.Foreseeing);
                ip[31].Value = BoxLong(item.ForeseeSeed);
                ip[32].Value = BoxOptLong(item.AlternateQualityType);
                ip[33].Value = BoxBool(item.Vestigial);
                ip[34].Value = BoxText(JsonOf(item.HeistBlueprint));
                ip[35].Value = BoxText(JsonOf(item.Chart));
                ip[36].Value = BoxText(JsonOf(item.RitualEncounter));
                ip[37].Value = BoxText(JsonOf(item.IncursionTemple));
                ip[38].Value = BoxText(JsonOf(item.ExpeditionSaga));
                ip[39].Value = BoxOptLong(item.BrequelFruitLevel);
                ip[40].Value = BoxBool(item.Foulborn);
                ip[41].Value = BoxText(JsonOf(item.MercenaryContract));
                ip[42].Value = BoxBool(item.MercenaryLocked);
                ip[43].Value = BoxLong(item.MemoryStrands);
                ip[44].Value = BoxLong(item.Intangibility);
                ip[45].Value = BoxOptLong(item.RequiredLevel);
                ip[46].Value = BoxOptLong(item.RelicStyle);
                ip[47].Value = BoxOptLong(item.ScryingAreaHash);
                ip[48].Value = BoxText(item.SkillBarGemId?.ToString("N"));
                ip[49].Value = BoxText(item.CustomName);
                ip[50].Value = BoxText(JsonOf(item.ContentData));
                ip[51].Value = BoxText(JsonOf(item.MapKey));
                ip[52].Value = BoxText(JsonOf(item.UltimatumTrial));
                ip[53].Value = BoxText(item.Note);
                ip[54].Value = BoxLong(item.SupportGemIndex);

                long itemId = (long)insert.ExecuteScalar()!;
                if (item.SkinTransferSource is { } donor)
                {
                    if (donor.SkinTransferSource is not null) throw new InvalidDataException("Nested skin transfers are not supported");
                    using var skinHandle = db.PreparedCommand(InsertSkinTransferSql, ConfigureInsertSkinTransfer);
                    try
                    {
                        skinHandle.Command.Parameters[0].Value = itemId;
                        skinHandle.Command.Parameters[1].Value = JsonSerializer.Serialize(donor, Json);
                        skinHandle.Command.ExecuteNonQuery();
                    }
                    catch { skinHandle.Discard(); throw; }
                }
                if (item.Mods is { Count: > 0 } itemMods)
                {
                    for (int i = 0; i < itemMods.Count; i++)
                    {
                        var m = itemMods[i];
                        mp[0].Value = itemId;
                        mp[1].Value = BoxLong(i);
                        mp[2].Value = m.Id;
                        mp[3].Value = BoxLong((long)m.Section);
                        mp[4].Value = FormatIntList(m.Values);
                        mod.ExecuteNonQuery();
                    }
                }
                if (item.Sockets is { Count: > 0 } sockets)
                    for (int i = 0; i < sockets.Count; i++)
                        if (sockets[i].Gem is { } gem) Add(inv, "socketed", itemId, i, null, gem);
                if (item.OriginalItem is { } original) Add(inv, "original", itemId, 0, null, original);
                return itemId;
            }

            for (int i = 0; i < items.Count; i++)
            {
                var entry = items[i];
                Add(entry.Inventory, entry.Role, null, entry.Ord, entry.Placement, entry.Item);
            }
        }
        catch
        {
            insertHandle.Discard();
            modHandle.Discard();
            throw;
        }
    }

    static readonly string[] ItemColumns =
    [
        "type", "item_level", "quality", "charges", "stack_size", "sockets", "links", "gem_experience", "rarity", "identified",
        "has_mods", "name", "gem_variant", "corrupted", "fractured", "mirrored", "gem_flags", "visual", "defence_base_roll",
        "influences", "split", "synthesised", "foreseeing", "foresee_seed", "alternate_quality_type", "vestigial",
        "heist_blueprint", "deepwater_chart", "ritual_encounter",
        "incursion_temple", "expedition_saga", "brequel_fruit_level", "foulborn", "mercenary_contract", "mercenary_locked",
        "memory_strands", "intangibility", "required_level", "relic_style", "scrying_area_hash", "skill_bar_gem_id", "custom_name",
        "content_data", "map_key", "ultimatum_trial", "note", "support_gem_index",
    ];

    static readonly SqliteType[] ItemParameterTypes =
    [
        SqliteType.Integer, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer,
        SqliteType.Text, SqliteType.Text, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer,
        SqliteType.Integer, SqliteType.Text, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer,
        SqliteType.Integer, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer,
        SqliteType.Integer, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer,
        SqliteType.Integer, SqliteType.Text, SqliteType.Text, SqliteType.Text, SqliteType.Text,
        SqliteType.Text, SqliteType.Integer, SqliteType.Integer, SqliteType.Text, SqliteType.Integer,
        SqliteType.Integer, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer, SqliteType.Integer,
        SqliteType.Text, SqliteType.Text, SqliteType.Text, SqliteType.Text, SqliteType.Text,
        SqliteType.Text, SqliteType.Integer,
    ];

    static readonly string[] PlacementParameters = ["$o", "$inv", "$role", "$parent", "$ord", "$placement", "$x", "$y"];
    static readonly string[] ItemParameters = ItemColumns.Select((_, i) => $"$c{i}").ToArray();
    static readonly string ItemColumnList = string.Join(", ", ItemColumns);
    static readonly string InsertCharacterItem = ItemInsertSql("character");
    static readonly string InsertStashItem = ItemInsertSql("stash");

    static readonly string SelectCharAllSkinsSql = "SELECT target, source FROM item_skin_transfers WHERE target IN (SELECT id FROM items WHERE character = $o)";
    static readonly string SelectCharInvSkinsSql = "SELECT target, source FROM item_skin_transfers WHERE target IN (SELECT id FROM items WHERE character = $o AND inventory = $i)";
    static readonly string SelectStashRangeSkinsSql = "SELECT target, source FROM item_skin_transfers WHERE target IN (SELECT id FROM items WHERE stash = $o AND inventory >= 0 AND inventory < $i)";
    static readonly string SelectStashInvSkinsSql = "SELECT target, source FROM item_skin_transfers WHERE target IN (SELECT id FROM items WHERE stash = $o AND inventory = $i)";

    static readonly string SelectCharAllModsSql = "SELECT item, mod, section, stat_values FROM item_mods WHERE item IN (SELECT id FROM items WHERE character = $o) ORDER BY item, ord";
    static readonly string SelectCharInvModsSql = "SELECT item, mod, section, stat_values FROM item_mods WHERE item IN (SELECT id FROM items WHERE character = $o AND inventory = $i) ORDER BY item, ord";
    static readonly string SelectStashRangeModsSql = "SELECT item, mod, section, stat_values FROM item_mods WHERE item IN (SELECT id FROM items WHERE stash = $o AND inventory >= 0 AND inventory < $i) ORDER BY item, ord";
    static readonly string SelectStashInvModsSql = "SELECT item, mod, section, stat_values FROM item_mods WHERE item IN (SELECT id FROM items WHERE stash = $o AND inventory = $i) ORDER BY item, ord";

    static readonly string SelectCharAllItemsSql = $"SELECT id, role, parent, ord, inventory, placement, x, y, {ItemColumnList} FROM items WHERE character = $o";
    static readonly string SelectCharInvItemsSql = $"SELECT id, role, parent, ord, inventory, placement, x, y, {ItemColumnList} FROM items WHERE character = $o AND inventory = $i";
    static readonly string SelectStashRangeItemsSql = $"SELECT id, role, parent, ord, inventory, placement, x, y, {ItemColumnList} FROM items WHERE stash = $o AND inventory >= 0 AND inventory < $i";
    static readonly string SelectStashInvItemsSql = $"SELECT id, role, parent, ord, inventory, placement, x, y, {ItemColumnList} FROM items WHERE stash = $o AND inventory = $i";

    static string ItemInsertSql(string column) =>
        $"INSERT INTO items ({column}, inventory, role, parent, ord, placement, x, y, {ItemColumnList}) " +
        $"VALUES ({string.Join(", ", PlacementParameters)}, {string.Join(", ", ItemParameters)}) RETURNING id";

    readonly record struct RawItem(long Id, string Role, long? Parent, int Ord, long? Inventory, uint Placement, byte X, byte Y, SavedItem Item);

    static SaveDatabase.PreparedCommandHandle PrepareItemFilter(SaveDatabase db, string sql, long id, long? secondArg)
    {
        if (secondArg is { } arg)
        {
            var h = db.PreparedCommand(sql, ConfigureOwnerInventory);
            h.Command.Parameters[0].Value = id;
            h.Command.Parameters[1].Value = BoxLong(arg);
            return h;
        }
        else
        {
            var h = db.PreparedCommand(sql, ConfigureOwnerOnly);
            h.Command.Parameters[0].Value = id;
            return h;
        }
    }

    static List<ItemRow> ReadItems(SaveDatabase db, Owner owner, long id, long? inventory, int? maxStashTabs = null)
    {
        if (owner == Owner.Stash && inventory is null && maxStashTabs is null)
            throw new ArgumentException("Stash bulk reads require maxStashTabs.", nameof(maxStashTabs));
        bool singleInv = inventory is not null;
        long? secondArg = singleInv ? inventory : maxStashTabs;
        string skinsSql = owner == Owner.Character
            ? (singleInv ? SelectCharInvSkinsSql : SelectCharAllSkinsSql)
            : (singleInv ? SelectStashInvSkinsSql : SelectStashRangeSkinsSql);
        string modsSql = owner == Owner.Character
            ? (singleInv ? SelectCharInvModsSql : SelectCharAllModsSql)
            : (singleInv ? SelectStashInvModsSql : SelectStashRangeModsSql);
        string itemsSql = owner == Owner.Character
            ? (singleInv ? SelectCharInvItemsSql : SelectCharAllItemsSql)
            : (singleInv ? SelectStashInvItemsSql : SelectStashRangeItemsSql);

        Dictionary<long, SavedItem>? donors = null;
        using (var h = PrepareItemFilter(db, skinsSql, id, secondArg))
        {
            try
            {
                using var r = h.Command.ExecuteReader();
                while (r.Read())
                {
                    var donor = JsonSerializer.Deserialize<SavedItem>(r.GetString(1), Json)
                        ?? throw new InvalidDataException("A saved skin-transfer source is null");
                    if (donor.SkinTransferSource is not null) throw new InvalidDataException("Nested skin transfers are not supported");
                    (donors ??= []).Add(r.GetInt64(0), donor);
                }
            }
            catch { h.Discard(); throw; }
        }

        Dictionary<long, List<SavedMod>>? mods = null;
        long lastModItem = -1;
        List<SavedMod>? lastModList = null;
        using (var h = PrepareItemFilter(db, modsSql, id, secondArg))
        {
            try
            {
                using var r = h.Command.ExecuteReader();
                while (r.Read())
                {
                    long item = r.GetInt64(0);
                    if (item != lastModItem || lastModList is null)
                    {
                        mods ??= [];
                        if (!mods.TryGetValue(item, out lastModList))
                            mods[item] = lastModList = [];
                        lastModItem = item;
                    }
                    lastModList.Add(new SavedMod(r.GetString(1), (ModSection)r.GetInt64(2), ParseIntList(r.GetString(3), item)));
                }
            }
            catch { h.Discard(); throw; }
        }

        var rows = new List<RawItem>();
        Dictionary<long, List<int>>? childrenByParent = null;
        using (var h = PrepareItemFilter(db, itemsSql, id, secondArg))
        {
            try
            {
                using var r = h.Command.ExecuteReader();
                while (r.Read())
                {
                    long rowId = ReqLong(r, 0, "id");
                    string role = ReqText(r, 1, "role");
                    long? parent = OptLong(r, 2, "parent");
                    int ord = (int)ReqLong(r, 3, "ord");
                    long? inv = OptLong(r, 4, "inventory");
                    uint placement = (uint)(OptLong(r, 5, "placement") ?? 0);
                    byte x = (byte)(OptLong(r, 6, "x") ?? 0);
                    byte y = (byte)(OptLong(r, 7, "y") ?? 0);

                    List<SavedSocket>? sockets = OptText(r, 13, "sockets") is { } socketsText ? ParseSockets(socketsText) : null;

                    List<SavedMod>? itemMods = OptBool(r, 18, "has_mods") == true
                        ? (mods is not null && mods.TryGetValue(rowId, out var ml) ? ml : [])
                        : null;

                    SavedItem? donor = donors is not null && donors.TryGetValue(rowId, out var d) ? d : null;
                    string? gemIdText = OptText(r, 48, "skill_bar_gem_id");
                    Guid? skillBarGemId = gemIdText is not null && Guid.TryParseExact(gemIdText, "N", out var parsedGemId) ? parsedGemId : null;

                    var item = new SavedItem(
                        (uint)ReqLong(r, 8, "type"),
                        (byte)ReqLong(r, 9, "item_level"),
                        (byte)ReqLong(r, 10, "quality"),
                        (int)ReqLong(r, 11, "charges"),
                        (ushort)ReqLong(r, 12, "stack_size"),
                        sockets,
                        OptText(r, 14, "links") is { } linksText ? ParseByteList(linksText) : null,
                        (int)ReqLong(r, 15, "gem_experience"),
                        (ItemRarity)ReqLong(r, 16, "rarity"),
                        ReqBool(r, 17, "identified"),
                        itemMods,
                        OptText(r, 19, "name") is { } nameText ? ParseUIntList(nameText) : null,
                        (int)ReqLong(r, 20, "gem_variant"),
                        ReqBool(r, 21, "corrupted"),
                        (byte)ReqLong(r, 22, "fractured"),
                        ReqBool(r, 23, "mirrored"),
                        (byte)ReqLong(r, 24, "gem_flags"),
                        (ushort?)OptLong(r, 25, "visual"),
                        (byte)ReqLong(r, 26, "defence_base_roll"),
                        (ItemInfluence)ReqLong(r, 27, "influences"),
                        ReqBool(r, 28, "split"),
                        ReqBool(r, 29, "synthesised"),
                        ReqBool(r, 30, "foreseeing"),
                        (uint)ReqLong(r, 31, "foresee_seed"),
                        (byte?)OptLong(r, 32, "alternate_quality_type"),
                        null,
                        OptBool(r, 33, "vestigial") == true,
                        OptJson<HeistBlueprintState>(r, 34, "heist_blueprint"))
                    {
                        SkinTransferSource = donor,
                        MemoryStrands = (byte)ReqLong(r, 43, "memory_strands"),
                        Intangibility = (byte)ReqLong(r, 44, "intangibility"),
                        RequiredLevel = (int?)OptLong(r, 45, "required_level"),
                        RelicStyle = (byte?)OptLong(r, 46, "relic_style"),
                        ScryingAreaHash = (ushort?)OptLong(r, 47, "scrying_area_hash"),
                        Chart = OptJson<ChartData?>(r, 35, "deepwater_chart"),
                        RitualEncounter = OptJson<RitualEncounterData?>(r, 36, "ritual_encounter"),
                        IncursionTemple = OptJson<IncursionTempleData?>(r, 37, "incursion_temple"),
                        UltimatumTrial = OptJson<UltimatumTrialData?>(r, 52, "ultimatum_trial"),
                        ExpeditionSaga = OptJson<ExpeditionSagaData?>(r, 38, "expedition_saga"),
                        BrequelFruitLevel = (uint?)OptLong(r, 39, "brequel_fruit_level"),
                        Foulborn = OptBool(r, 40, "foulborn") == true,
                        MercenaryContract = OptJson<MercenaryContractData?>(r, 41, "mercenary_contract"),
                        MercenaryLocked = OptBool(r, 42, "mercenary_locked") == true,
                        CustomName = OptText(r, 49, "custom_name"),
                        Note = OptText(r, 53, "note"),
                        ContentData = OptJson<Dictionary<string, string>>(r, 50, "content_data"),
                        MapKey = OptJson<MapKeyData>(r, 51, "map_key"),
                        SupportGemIndex = (ushort)Math.Clamp(OptLong(r, 54, "support_gem_index") ?? 0, 0, ushort.MaxValue),
                        SkillBarGemId = skillBarGemId,
                    };

                    int idx = rows.Count;
                    rows.Add(new RawItem(rowId, role, parent, ord, inv, placement, x, y, item));
                    if (parent is { } parentId)
                    {
                        childrenByParent ??= [];
                        if (!childrenByParent.TryGetValue(parentId, out var list))
                            childrenByParent[parentId] = list = [];
                        list.Add(idx);
                    }
                }
            }
            catch { h.Discard(); throw; }
        }

        SavedItem Build(int idx)
        {
            var raw = rows[idx];
            var item = raw.Item;
            if (childrenByParent is null || !childrenByParent.TryGetValue(raw.Id, out var childIndices))
                return item;
            SavedItem? original = null;
            long originalId = long.MaxValue;
            for (int i = 0; i < childIndices.Count; i++)
            {
                int childIdx = childIndices[i];
                var child = rows[childIdx];
                if (child.Role == "socketed")
                {
                    var gem = Build(childIdx);
                    if (item.Sockets is { } s && (uint)child.Ord < (uint)s.Count)
                    {
                        if (s[child.Ord].Gem is not null)
                            throw new ArgumentException($"An item with the same socket ordinal {child.Ord} has already been added.");
                        s[child.Ord] = new SavedSocket(s[child.Ord].Colour, gem);
                    }
                }
                else if (child.Role == "original" && (original is null || child.Id < originalId))
                {
                    originalId = child.Id;
                    original = Build(childIdx);
                }
            }
            return original is not null ? item with { OriginalItem = original } : item;
        }

        var result = new List<ItemRow>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var raw = rows[i];
            if (raw.Parent is not null) continue;
            result.Add(new ItemRow(raw.Id, raw.Role, null, raw.Ord, raw.Inventory, raw.Placement, raw.X, raw.Y, Build(i)));
        }
        if (result.Count > 1)
            result.Sort(static (a, b) =>
            {
                int cmp = Nullable.Compare(a.Inventory, b.Inventory);
                if (cmp != 0) return cmp;
                cmp = a.Ord.CompareTo(b.Ord);
                return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
            });
        return result;
    }

    // ---------------------------------------------------------------- the move from JSON

    /// <summary>
    /// Moves the JSON saves (characters, deleted_characters, stashes with stash_tabs) into the save tables, once: each save is
    /// written, read back and compared with the JSON it came from, all in one transaction. A save that can't be read or
    /// does not come back the same stops it (and the Gateway) with nothing changed. The JSON tables are left as they were,
    /// and a copy of the database is made first. Returns how many saves were moved.
    /// </summary>
    public static int Migrate(SaveDatabase db, Action<string>? log = null)
    {
        log ??= Console.WriteLine;
        if (db.Relational) return 0;
        long rows = db.Read(() =>
        {
            using var c = db.Command("SELECT (SELECT count(*) FROM characters) + (SELECT count(*) FROM deleted_characters) + (SELECT count(*) FROM stashes)");
            return (long)c.ExecuteScalar()!;
        });
        if (rows > 0)
        {
            string backup = $"{db.Path}.backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
            db.Read(() => { using var c = db.Command("VACUUM INTO $path", ("$path", backup)); return c.ExecuteNonQuery(); });
            log($"[saves] copy of {db.Path} before the saves move into tables: {backup}");
        }
        int moved = db.Atomically(() =>
        {
            var cache = CacheFor(db);
            int count = 0;
            foreach (var (name, json) in Pairs(db, "SELECT name, save FROM characters ORDER BY name"))
            {
                var save = Parse<Save>(db, json, $"character {name}");
                long id = Insert(db, "INSERT INTO character_saves (name, has_inventories) VALUES ($name, 0) RETURNING id", ("$name", name));
                WriteCharacterRow(db, cache, id, save);
                Same(json, ReadCharacter(db, id), $"character {name}");
                count++;
            }
            foreach (var (name, deleted, json) in Triples(db, "SELECT name, deleted_utc, save FROM deleted_characters ORDER BY rowid"))
            {
                var save = Parse<Save>(db, json, $"deleted character {name}");
                long id = Insert(db, "INSERT INTO character_saves (name, deleted_utc, has_inventories) VALUES ($name, $at, 0) RETURNING id",
                    ("$name", name), ("$at", deleted));
                WriteCharacterRow(db, cache, id, save);
                Same(json, ReadCharacter(db, id), $"deleted character {name}");
                count++;
            }
            foreach (var (account, json) in Pairs(db, "SELECT account, save FROM stashes ORDER BY account"))
            {
                var header = Parse<AccountStash.Save>(db, json, $"stash {account}");
                WriteStash(db, account, header with { Tabs = [.. header.Tabs.Select(t => t with { Items = [] })] });
                var tabRows = Pairs(db, "SELECT tab, items FROM stash_tabs WHERE account = $a ORDER BY tab", ("$a", account))
                    .ToDictionary(t => int.Parse(t.Item1), t => t.Item2);
                // A stash imported from before tabs had rows of their own keeps a tab's items in its header.
                foreach (int tab in Enumerable.Range(0, header.Tabs.Count).Union(tabRows.Keys).Order())
                {
                    var items = tabRows.TryGetValue(tab, out string? tabJson)
                        ? Parse<List<SavedPlacement>>(db, tabJson, $"stash {account} tab {tab}") : header.Tabs[tab].Items;
                    WriteStashTab(db, account, tab, items);
                    Same(JsonSerializer.Serialize(items, Json), LoadStashTab(db, account, tab), $"stash {account} tab {tab}");
                }
                Same(JsonSerializer.Serialize(header with { Tabs = [.. header.Tabs.Select(t => t with { Items = [] })] }, Json),
                    LoadStash(db, account), $"stash {account}");
                count++;
            }
            db.SetMeta(SaveDatabase.RelationalKey, DateTime.UtcNow.ToString("O"));
            return count;
        });
        if (moved > 0) log($"[saves] {moved} save(s) moved into the save tables of {db.Path}; the JSON tables are kept as they were");
        return moved;
    }

    static T Parse<T>(SaveDatabase db, string json, string what) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Json) ?? throw new JsonException("null"); }
        catch (JsonException e) { throw new GameServer.Core.Saves.UnreadableSaveException(db.Path, $"{what} in {db.Path} can't be read ({e.Message}); nothing was moved", e); }
    }

    /// <summary>Throws unless <paramref name="back"/> is the save of <paramref name="json"/>: the same JSON once object keys
    /// are in order, known fields use current defaults and scalar forms, and null or empty objects are left out.
    /// Unknown input fields remain part of the comparison.</summary>
    static void Same(string json, object? back, string what)
    {
        var original = JsonNode.Parse(json);
        if (back is not null)
        {
            var parsed = JsonSerializer.Deserialize(json, back.GetType(), Json);
            original = WithDefaults(original, JsonSerializer.SerializeToNode(parsed, back.GetType(), Json));
        }
        string want = Canonical(original), got = Canonical(back is null ? null : JsonSerializer.SerializeToNode(back, back.GetType(), Json));
        if (want != got)
            throw new InvalidDataException($"{what} does not come back the same from the save tables; nothing was moved. " +
                $"Saved: {Shorten(want)} Read: {Shorten(got)}");
        static string Shorten(string s) => s.Length > 400 ? s[..400] + "..." : s;
    }

    // Known fields use the current record's defaults and scalar forms; unknown input fields stay in the loss guard.
    static JsonNode? WithDefaults(JsonNode? original, JsonNode? parsed)
    {
        if (original is JsonObject target && parsed is JsonObject model)
        {
            foreach (var field in model)
                if (!target.ContainsKey(field.Key)) target[field.Key] = field.Value?.DeepClone();
                else
                {
                    var normalized = WithDefaults(target[field.Key], field.Value);
                    if (!ReferenceEquals(normalized, target[field.Key])) target[field.Key] = normalized;
                }
        }
        else if (original is JsonArray targetArray && parsed is JsonArray modelArray)
            for (int i = 0; i < Math.Min(targetArray.Count, modelArray.Count); i++)
            {
                var normalized = WithDefaults(targetArray[i], modelArray[i]);
                if (!ReferenceEquals(normalized, targetArray[i])) targetArray[i] = normalized;
            }
        return original is JsonValue && parsed is JsonValue ? parsed.DeepClone() : original;
    }

    static string Canonical(JsonNode? node) => Normalize(node)?.ToJsonString() ?? "null";

    static JsonNode? Normalize(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Select(p => (p.Key, Value: Normalize(p.Value)))
            .Where(p => p.Value is not null && p.Value is not JsonObject { Count: 0 })
            .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, p.Value))),
        JsonArray a => new JsonArray([.. a.Select(Normalize)]),
        JsonValue v when v.GetValueKind() == JsonValueKind.Null => null,
        _ => node?.DeepClone(),
    };

    // ---------------------------------------------------------------- helpers

    static readonly object[] BoxedBytes = [.. Enumerable.Range(0, 256).Select(static i => (object)(long)i)];

    static object BoxLong(long value) => (ulong)value < 256UL ? BoxedBytes[value] : value;
    static object BoxBool(bool value) => value ? BoxedBytes[1] : BoxedBytes[0];
    static object BoxOptBool(bool? value) => value is { } b ? BoxBool(b) : DBNull.Value;
    static object BoxOptLong(long? value) => value is { } v ? BoxLong(v) : DBNull.Value;
    static object BoxOptLong(uint? value) => value is { } v ? BoxLong(v) : DBNull.Value;
    static object BoxOptLong(ushort? value) => value is { } v ? BoxLong(v) : DBNull.Value;
    static object BoxOptLong(byte? value) => value is { } v ? BoxLong(v) : DBNull.Value;
    static object BoxOptLong(int? value) => value is { } v ? BoxLong(v) : DBNull.Value;
    static object BoxText(string? value) => (object?)value ?? DBNull.Value;

    static long? OptLong(SqliteDataReader r, int ord, string column)
    {
        if (r.IsDBNull(ord)) return null;
        if (r.GetFieldType(ord) != typeof(long))
            throw new InvalidDataException($"{column} is {r.GetValue(ord).GetType().Name}, not an integer");
        return r.GetInt64(ord);
    }

    static long ReqLong(SqliteDataReader r, int ord, string column) =>
        OptLong(r, ord, column) ?? throw new InvalidDataException($"{column} is null");

    static bool? OptBool(SqliteDataReader r, int ord, string column) =>
        OptLong(r, ord, column) is { } v ? v != 0 : null;

    static bool ReqBool(SqliteDataReader r, int ord, string column) =>
        ReqLong(r, ord, column) != 0;

    static string? OptText(SqliteDataReader r, int ord, string column)
    {
        if (r.IsDBNull(ord)) return null;
        if (r.GetFieldType(ord) != typeof(string))
            throw new InvalidDataException($"{column} is {r.GetValue(ord)}");
        return r.GetString(ord);
    }

    static string ReqText(SqliteDataReader r, int ord, string column) =>
        OptText(r, ord, column) ?? throw new InvalidDataException($"{column} is null");

    static T? OptJson<T>(SqliteDataReader r, int ord, string column) =>
        OptText(r, ord, column) is { } text ? JsonSerializer.Deserialize<T>(text, Json) : default;

    static string FormatIntList(List<int>? values)
    {
        if (values is null) return "null";
        int count = values.Count;
        if (count == 0) return "[]";
        if (count <= 5)
        {
            Span<char> buf = stackalloc char[64];
            int pos = 0;
            buf[pos++] = '[';
            bool ok = true;
            for (int i = 0; i < count; i++)
            {
                if (i > 0) buf[pos++] = ',';
                if (!values[i].TryFormat(buf[pos..], out int written, provider: CultureInfo.InvariantCulture))
                {
                    ok = false;
                    break;
                }
                pos += written;
            }
            if (ok && pos < buf.Length)
            {
                buf[pos++] = ']';
                return new string(buf[..pos]);
            }
        }
        var sb = new System.Text.StringBuilder(count * 6 + 2);
        sb.Append('[');
        for (int i = 0; i < count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(CultureInfo.InvariantCulture, $"{values[i]}");
        }
        sb.Append(']');
        return sb.ToString();
    }

    static ReadOnlySpan<char> TrimJsonWhitespace(ReadOnlySpan<char> span)
    {
        int start = 0;
        while (start < span.Length && IsJsonWhitespace(span[start])) start++;
        int end = span.Length;
        while (end > start && IsJsonWhitespace(span[end - 1])) end--;
        return span[start..end];
    }

    static List<int> ParseIntList(string text, long itemId)
    {
        ReadOnlySpan<char> span = TrimJsonWhitespace(text.AsSpan());
        if (span.Length >= 2 && span[0] == '[' && span[^1] == ']')
        {
            span = TrimJsonWhitespace(span[1..^1]);
            if (span.IsEmpty) return [];
            int count = 1;
            for (int i = 0; i < span.Length && count < 64; i++)
                if (span[i] == ',') count++;
            var result = new List<int>(count);
            int pos = 0;
            bool ok = true;
            while (pos < span.Length)
            {
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                int start = pos;
                if (pos < span.Length && span[pos] == '-') pos++;
                int digitsStart = pos;
                while (pos < span.Length && (uint)(span[pos] - '0') <= 9u) pos++;
                if (pos == digitsStart || !int.TryParse(span[start..pos], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int v))
                {
                    ok = false;
                    break;
                }
                if (pos - digitsStart > 1 && span[digitsStart] == '0')
                {
                    ok = false;
                    break;
                }
                result.Add(v);
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                if (pos == span.Length) break;
                if (span[pos] != ',') { ok = false; break; }
                pos++;
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                if (pos == span.Length) { ok = false; break; }
            }
            if (ok) return result;
        }
        return JsonSerializer.Deserialize<List<int>>(text, Json)
            ?? throw new InvalidDataException($"item {itemId}: mod values are null");
    }

    static bool IsJsonWhitespace(char c) => c is ' ' or '\t' or '\r' or '\n';

    static List<SavedSocket>? ParseSockets(string text)
    {
        ReadOnlySpan<char> span = TrimJsonWhitespace(text.AsSpan());
        if (span.Length >= 2 && span[0] == '[' && span[^1] == ']')
        {
            span = TrimJsonWhitespace(span[1..^1]);
            if (span.IsEmpty) return [];
            int count = 1;
            for (int i = 0; i < span.Length && count < 64; i++)
                if (span[i] == ',') count++;
            var result = new List<SavedSocket>(count);
            int pos = 0;
            bool ok = true;
            while (pos < span.Length)
            {
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                int start = pos;
                while (pos < span.Length && (uint)(span[pos] - '0') <= 9u) pos++;
                if (pos == start || (pos - start > 1 && span[start] == '0') || !byte.TryParse(span[start..pos], NumberStyles.None, CultureInfo.InvariantCulture, out byte v))
                {
                    ok = false;
                    break;
                }
                result.Add(new SavedSocket((SocketColour)v, null));
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                if (pos == span.Length) break;
                if (span[pos] != ',') { ok = false; break; }
                pos++;
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                if (pos == span.Length) { ok = false; break; }
            }
            if (ok) return result;
        }
        if (JsonSerializer.Deserialize<List<SocketColour>>(text, Json) is not { } colours) return null;
        var fallback = new List<SavedSocket>(colours.Count);
        for (int i = 0; i < colours.Count; i++) fallback.Add(new SavedSocket(colours[i], null));
        return fallback;
    }

    static List<byte>? ParseByteList(string text)
    {
        ReadOnlySpan<char> span = TrimJsonWhitespace(text.AsSpan());
        if (span.Length >= 2 && span[0] == '[' && span[^1] == ']')
        {
            span = TrimJsonWhitespace(span[1..^1]);
            if (span.IsEmpty) return [];
            int count = 1;
            for (int i = 0; i < span.Length && count < 64; i++)
                if (span[i] == ',') count++;
            var result = new List<byte>(count);
            int pos = 0;
            bool ok = true;
            while (pos < span.Length)
            {
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                int start = pos;
                while (pos < span.Length && (uint)(span[pos] - '0') <= 9u) pos++;
                if (pos == start || (pos - start > 1 && span[start] == '0') || !byte.TryParse(span[start..pos], NumberStyles.None, CultureInfo.InvariantCulture, out byte v))
                {
                    ok = false;
                    break;
                }
                result.Add(v);
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                if (pos == span.Length) break;
                if (span[pos] != ',') { ok = false; break; }
                pos++;
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                if (pos == span.Length) { ok = false; break; }
            }
            if (ok) return result;
        }
        return JsonSerializer.Deserialize<List<byte>>(text, Json);
    }

    static List<uint>? ParseUIntList(string text)
    {
        ReadOnlySpan<char> span = TrimJsonWhitespace(text.AsSpan());
        if (span.Length >= 2 && span[0] == '[' && span[^1] == ']')
        {
            span = TrimJsonWhitespace(span[1..^1]);
            if (span.IsEmpty) return [];
            int count = 1;
            for (int i = 0; i < span.Length && count < 64; i++)
                if (span[i] == ',') count++;
            var result = new List<uint>(count);
            int pos = 0;
            bool ok = true;
            while (pos < span.Length)
            {
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                int start = pos;
                while (pos < span.Length && (uint)(span[pos] - '0') <= 9u) pos++;
                if (pos == start || (pos - start > 1 && span[start] == '0') || !uint.TryParse(span[start..pos], NumberStyles.None, CultureInfo.InvariantCulture, out uint v))
                {
                    ok = false;
                    break;
                }
                result.Add(v);
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                if (pos == span.Length) break;
                if (span[pos] != ',') { ok = false; break; }
                pos++;
                while (pos < span.Length && IsJsonWhitespace(span[pos])) pos++;
                if (pos == span.Length) { ok = false; break; }
            }
            if (ok) return result;
        }
        return JsonSerializer.Deserialize<List<uint>>(text, Json);
    }

    static string? JsonOf<T>(T? value) => value is null ? null : JsonSerializer.Serialize(value, Json);

    static object Value(object? value) => value switch
    {
        null => DBNull.Value,
        bool b => b ? 1L : 0L,
        byte or ushort or uint or int or long => Convert.ToInt64(value),
        float f => (double)f,
        _ => value,
    };

    static Dictionary<TKey, TValue>? NullIfEmpty<TKey, TValue>(Dictionary<TKey, TValue> map) where TKey : notnull => map.Count == 0 ? null : map;

    static long Insert(SaveDatabase db, string sql, params (string, object)[] parameters)
    {
        using var c = db.Command(sql, parameters);
        return (long)c.ExecuteScalar()!;
    }

    static void Run(SaveDatabase db, string sql, params (string, object)[] parameters)
    {
        using var c = db.Command(sql, parameters);
        c.ExecuteNonQuery();
    }

    static List<Row> Rows(SaveDatabase db, string sql, long save)
    {
        using var c = db.Command(sql, ("$s", save));
        using var r = c.ExecuteReader();
        var list = new List<Row>();
        while (r.Read()) list.Add(new Row(r).Detach());
        return list;
    }

    static List<(string, string)> Pairs(SaveDatabase db, string sql, params (string, object)[] parameters)
    {
        using var c = db.Command(sql, parameters);
        using var r = c.ExecuteReader();
        var list = new List<(string, string)>();
        while (r.Read()) list.Add((Convert.ToString(r.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!, r.GetString(1)));
        return list;
    }

    static List<(string, string, string)> Triples(SaveDatabase db, string sql)
    {
        using var c = db.Command(sql);
        using var r = c.ExecuteReader();
        var list = new List<(string, string, string)>();
        while (r.Read()) list.Add((r.GetString(0), r.GetString(1), r.GetString(2)));
        return list;
    }

    /// <summary>A row's columns by name; <see cref="Detach"/> copies them out of the reader.</summary>
    sealed class Row
    {
        readonly Dictionary<string, object?> _values;

        public Row(SqliteDataReader r)
        {
            _values = new Dictionary<string, object?>(r.FieldCount, StringComparer.Ordinal);
            for (int i = 0; i < r.FieldCount; i++) _values[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
        }

        public Row Detach() => this;

        public long? Long(string column) => _values[column] switch
        {
            null => null,
            long l => l,
            var v => throw new InvalidDataException($"{column} is {v.GetType().Name}, not an integer"),
        };

        public double? Real(string column) => _values[column] switch { null => null, double d => d, long l => l, var v => throw new InvalidDataException($"{column} is {v}") };

        public bool? Bool(string column) => Long(column) is { } v ? v != 0 : null;

        public string? Text(string column) => _values[column] switch { null => null, string s => s, var v => throw new InvalidDataException($"{column} is {v}") };

        public T? Json<T>(string column) => Text(column) is { } text ? JsonSerializer.Deserialize<T>(text, SaveRows.Json) : default;
    }
}
