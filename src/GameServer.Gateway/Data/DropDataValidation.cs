using GameServer.Storage;

/// <summary>
/// Load-time checks of the drop tables (Agents/docs/dev/drop-data-schema.md): a bad row throws one
/// <see cref="InvalidOperationException"/> naming the table, the row key and the value, so the first load stops the
/// server and a reload keeps the previous snapshot.
/// </summary>
public static class DropDataValidation
{
    /// <summary>Reads and checks every drop and unique-weight table of <paramref name="store"/>; publishes nothing.</summary>
    public static void Validate(GameDataStore store) => Validate(store, DropTableData.Load(store));

    internal static void Validate(GameDataStore store, DropTableData data)
    {
        Weights(store.LoadUniqueWeights(), "unique_weights");
        Weights(store.LoadUniqueWeightOverrides(), "unique_weight_overrides");
        Drops(data);
    }

    public static void Weights(IEnumerable<GameDataStore.UniqueWeightRow> rows, string table)
    {
        foreach (var r in rows)
        {
            Chance(table, $"name={r.Name}", "weight", r.Weight, nullable: false);
            Chance(table, $"name={r.Name}", "ruthless_weight", r.RuthlessWeight, nullable: false);
            Confidence(table, $"name={r.Name}", r.Confidence);
        }
    }

    public static void Drops(GameDataStore store) => Drops(DropTableData.Load(store));

    internal static void Drops(DropTableData data)
    {
        foreach (var r in data.CurrencyWeights)
        {
            string key = $"currency_id={r.CurrencyId}";
            Weight("drop_currency_weights", key, "weight", r.Weight);
            Level("drop_currency_weights", key, "drop_level", r.DropLevel, 1);
            Confidence("drop_currency_weights", key, r.Confidence);
        }
        foreach (var r in data.CurrencySources)
        {
            string key = $"currency_id={r.CurrencyId}, source={r.SourceKind}/{r.SourceId}";
            Weight("drop_currency_sources", key, "weight", r.Weight);
            Level("drop_currency_sources", key, "drop_level", r.DropLevel, 1);
            Confidence("drop_currency_sources", key, r.Confidence);
        }
        foreach (var r in data.BossItems)
        {
            string key = $"boss_id={r.BossId}, item_id={r.ItemId}";
            Chance("drop_boss_items", key, "chance", r.Chance, nullable: true);
            Chance("drop_boss_items", key, "override chance", r.OverrideChance, nullable: true);
            Confidence("drop_boss_items", key, r.Confidence);
        }
        foreach (var r in data.CardAreas)
        {
            string key = $"area_id={r.AreaId}, card_id={r.CardId}";
            Level("drop_card_areas", key, "min_map_tier", r.MinMapTier, 0, 16);
            Confidence("drop_card_areas", key, r.Confidence);
        }
        foreach (var r in data.CardSources)
        {
            string key = $"card_id={r.CardId}, source={r.SourceKind}/{r.SourceId}";
            if (r.MinMapTier is { } tier) Level("drop_card_sources", key, "min_map_tier", tier, 0, 16);
            Level("drop_card_sources", key, "drop_level", r.DropLevel, 0); // 0 = any level
            Confidence("drop_card_sources", key, r.Confidence);
        }
        foreach (var r in data.ItemWeights)
        {
            string key = $"category={r.Category}, item_id={r.ItemId}";
            Weight("drop_item_weights", key, "weight", r.Weight);
            Confidence("drop_item_weights", key, r.Confidence);
        }
        foreach (var r in data.BossPools)
        {
            string key = $"boss_id={r.BossId}, group={r.PoolGroup}, item_id={r.ItemId}";
            Weight("drop_boss_pools", key, "weight_or_chance", r.WeightOrChance);
            Confidence("drop_boss_pools", key, r.Confidence);
        }
        foreach (var r in data.RewardPools)
        {
            string key = $"pool_id={r.PoolId}, entry_id={r.EntryId}";
            Weight("drop_reward_pools", key, "weight", r.Weight);
            Level("drop_reward_pools", key, "min_level", r.MinLevel, 0); // 0 = no minimum (the table CHECK allows it)
            Confidence("drop_reward_pools", key, r.Confidence);
            if (r.EntryKind is not ("item" or "unique" or "opaque"))
                Fail("drop_reward_pools", key, "entry_kind", r.EntryKind, "must be item, unique or opaque");
        }
        // The snapshot keys unique_drop_levels by name ignoring case, while the table key is case-sensitive.
        var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in data.UniqueDropLevels)
        {
            if (!uniqueNames.Add(r.Name))
                Fail("unique_drop_levels", $"name={r.Name}", "name", r.Name, "duplicates another name when case is ignored");
            Level("unique_drop_levels", $"name={r.Name}", "min_drop_level", r.MinDropLevel, 1);
            Confidence("unique_drop_levels", $"name={r.Name}", r.Confidence);
        }
        Constants(data.LootConstants);
        BossPolicies(data);
    }

    /// <summary>Every pool/item row names a boss in <c>drop_bosses</c>, and a <c>per_boss</c> or <c>pinnacle</c> boss has
    /// enabled rows (otherwise it would silently roll the global pool); <c>global</c>, <c>campaign</c> and <c>unique_map</c>
    /// bosses may have rows.</summary>
    static void BossPolicies(DropTableData data)
    {
        var bosses = data.Bosses;
        var known = new Dictionary<string, GameDataStore.BossRow>(bosses.Count, StringComparer.Ordinal);
        foreach (var b in bosses)
        {
            known[b.BossId] = b;
            if (b.PoolPolicy is not ("per_boss" or "global" or "campaign" or "unique_map" or "pinnacle"))
                Fail("drop_bosses", $"boss_id={b.BossId}", "pool_policy", b.PoolPolicy, "must be per_boss, global, campaign, unique_map or pinnacle");
        }
        var withRows = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in data.BossPools)
        {
            if (!known.ContainsKey(r.BossId))
                Fail("drop_boss_pools", $"boss_id={r.BossId}, group={r.PoolGroup}, item_id={r.ItemId}", "boss_id", r.BossId, "is not in drop_bosses");
            if (r.Enabled) withRows.Add(r.BossId);
        }
        foreach (var r in data.BossItems)
        {
            if (r.Source == "operator override") { withRows.Add(r.BossId); continue; } // override-only pair, owned by the operator
            if (!known.ContainsKey(r.BossId))
                Fail("drop_boss_items", $"boss_id={r.BossId}, item_id={r.ItemId}", "boss_id", r.BossId, "is not in drop_bosses");
            withRows.Add(r.BossId);
        }
        foreach (var b in bosses)
            if (b.Enabled && b.PoolPolicy is "per_boss" or "pinnacle" && !withRows.Contains(b.BossId))
                Fail("drop_bosses", $"boss_id={b.BossId}", "pool_policy", b.PoolPolicy, "needs enabled drop_boss_pools or drop_boss_items rows");
    }

    static void Constants(IReadOnlyList<GameDataStore.LootConstantRow> rows)
    {
        var values = new Dictionary<string, double>(rows.Count, StringComparer.Ordinal);
        foreach (var r in rows) values[r.Key] = r.Value;
        foreach (var r in rows)
        {
            string key = $"key={r.Key}";
            if (!double.IsFinite(r.Value)) Fail("loot_constants", key, "value", r.Value, "must be a finite number");
            if (string.IsNullOrWhiteSpace(r.Source)) Fail("loot_constants", key, "source", r.Source, "must not be empty");
            Confidence("loot_constants", key, r.Confidence);
            // A <prefix>.min / <prefix>.max (or _min / _max) pair feeds Random.Next(min, max): min above max throws there.
            if (MaxKey(r.Key) is { } maxKey && values.TryGetValue(maxKey, out var max) && r.Value > max)
                Fail("loot_constants", key, "value", r.Value, $"must not exceed {maxKey} = {FormatValue(max)}");
        }
    }

    static string? MaxKey(string key) =>
        key.EndsWith(".min", StringComparison.Ordinal) || key.EndsWith("_min", StringComparison.Ordinal) ? string.Concat(key.AsSpan(0, key.Length - 3), "max") : null;

    static void Weight(string table, string key, string column, double value)
    {
        if (!double.IsFinite(value) || value < 0) Fail(table, key, column, value, "must be a finite number >= 0");
    }

    static void Chance(string table, string key, string column, double? value, bool nullable)
    {
        if (value is null) { if (!nullable) Fail(table, key, column, "NULL", "must not be NULL"); return; }
        if (!double.IsFinite(value.Value) || value < 0 || value > 1) Fail(table, key, column, value, "must be a finite number in 0..1");
    }

    static void Level(string table, string key, string column, int value, int min, int max = 100)
    {
        if (value < min || value > max) Fail(table, key, column, value, $"must be in {min}..{max}");
    }

    static void Confidence(string table, string key, string value)
    {
        if (value is not ("verified" or "estimated" or "unknown"))
            Fail(table, key, "confidence", value, "must be verified, estimated or unknown");
    }

    static void Fail(string table, string key, string column, object? value, string rule) =>
        throw new InvalidOperationException($"{table} {key}: {column} = {FormatValue(value)} {rule}");

    static string FormatValue(object? value) =>
        value is double d ? d.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : value?.ToString() ?? "NULL";
}
