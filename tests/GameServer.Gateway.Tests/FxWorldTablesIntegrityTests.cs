using System.Text.Json;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class FxWorldTablesIntegrityTests : IDisposable
{
    readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"fx-world-integrity-{Guid.NewGuid():N}");

    public FxWorldTablesIntegrityTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    Microsoft.Data.Sqlite.SqliteConnection OpenMigratedWorld()
    {
        var db = SqlUpdater.Open(Path.Combine(_tempDir, "world.db"));
        SqlUpdater.Update(db, "world", Path.Combine(Directory.GetCurrentDirectory(), "sql"), _ => { });
        return db;
    }

    static long Count(Microsoft.Data.Sqlite.SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public void Fx_tables_and_views_populate_with_valid_schema_json_and_referential_integrity()
    {
        using var db = OpenMigratedWorld();

        // Core tables & view are populated
        Assert.True(Count(db, "SELECT count(*) FROM fx_rules") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_rule_sources") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_rule_when") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_rule_if") >= 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_rule_do") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_stat_notes") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_stats") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_quantities") >= 28);
        Assert.True(Count(db, "SELECT count(*) FROM fx_reads_as") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_modifiers") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_item_local") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_per_attribute") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_aliases") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM fx_aura_effects") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM effect_skills") > 0);
        Assert.True(Count(db, "SELECT count(*) FROM effect_buffs") > 0);

        // No orphan rule children
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_rule_sources WHERE rule NOT IN (SELECT id FROM fx_rules)"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_rule_when WHERE rule NOT IN (SELECT id FROM fx_rules)"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_rule_if WHERE rule NOT IN (SELECT id FROM fx_rules)"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_rule_do WHERE rule NOT IN (SELECT id FROM fx_rules)"));

        // Every enabled rule has at least one source, trigger, and action
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_rules r WHERE r.enabled = 1 AND NOT EXISTS (SELECT 1 FROM fx_rule_sources s WHERE s.rule = r.id)"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_rules r WHERE r.enabled = 1 AND NOT EXISTS (SELECT 1 FROM fx_rule_when w WHERE w.rule = r.id)"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_rules r WHERE r.enabled = 1 AND NOT EXISTS (SELECT 1 FROM fx_rule_do d WHERE d.rule = r.id)"));

        // Blank required fields check
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_rules WHERE trim(id) = '' OR trim(book) = '' OR trim(title) = ''"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_modifiers WHERE trim(stat) = '' OR trim(quantity) = '' OR trim(target) = ''"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_aliases WHERE trim(stat) = '' OR trim(counts_as) = ''"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_per_attribute WHERE trim(stat) = '' OR trim(counts_as) = '' OR every <= 0"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_item_local WHERE trim(stat) = '' OR trim(counts_as) = ''"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_reads_as WHERE trim(stat) = '' OR trim(reads) = ''"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM fx_aura_effects WHERE trim(family) = '' OR trim(stat) = ''"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM effect_skills WHERE trim(effect) = '' OR trim(how) = '' OR hits < 1 OR every < 0 OR spread < 0"));
        Assert.Equal(0, Count(db, "SELECT count(*) FROM effect_buffs WHERE trim(effect) = '' OR (buff IS NULL AND routine IS NULL)"));

        // Parse every JSON column across rule and modifier tables
        foreach (var query in new[]
        {
            "SELECT 'fx_rule_when.args:' || rule, args FROM fx_rule_when",
            "SELECT 'fx_rule_if.args:' || rule, args FROM fx_rule_if",
            "SELECT 'fx_rule_do.args:' || rule, args FROM fx_rule_do",
            "SELECT 'fx_rule_do.target_args:' || rule, target_args FROM fx_rule_do",
            "SELECT 'fx_rule_do.value:' || rule, value FROM fx_rule_do",
            "SELECT 'fx_rule_do.timers:' || rule, timers FROM fx_rule_do",
            "SELECT 'fx_modifiers.conditions:' || stat, conditions FROM fx_modifiers",
            "SELECT 'effect_buffs.stats:' || effect, stats FROM effect_buffs",
        })
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = query;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string row = reader.GetString(0);
                string json = reader.GetString(1);
                using var doc = JsonDocument.Parse(json);
                bool valid = row.StartsWith("fx_rule_do.value:", StringComparison.Ordinal)
                    ? doc.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Number or JsonValueKind.String
                    : doc.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
                Assert.True(valid, $"Unexpected JSON kind {doc.RootElement.ValueKind} in {row}");
            }
        }
    }
}
