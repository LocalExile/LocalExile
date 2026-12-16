using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameServer.Core;
using Microsoft.Data.Sqlite;

namespace GameServer.Gateway.Tests;

public sealed class MergedContentSnapshotTests : IDisposable
{
    readonly string cache = Directory.CreateTempSubdirectory().FullName;
    string Map => Path.Combine(cache, "content-row-map.json");

    public void Dispose()
    {
        ClientTables.ClearOverlay();
        Directory.Delete(cache, true);
    }

    // Actual game 1 BuffDefinitions layout in the shipped schema, including two foreign-row array elements.
    byte[] Buffs()
    {
        const int size = 314;
        using var bytes = new MemoryStream();
        using var w = new BinaryWriter(bytes);
        w.Write(3);
        w.Write(new byte[3 * size]);
        long start = bytes.Position;
        w.Write(0xBBBBBBBBBBBBBBBBUL);
        int Text(string value)
        {
            int offset = (int)(bytes.Position - start);
            w.Write(Encoding.Unicode.GetBytes(value + "\0\0"));
            return offset;
        }
        int empty = Text(""), behaviour = Text("QuickGuardBuff");
        for (int i = 0; i < 3; i++)
        {
            void Set(int pos, int value) => BinaryPrimitives.WriteInt32LittleEndian(bytes.GetBuffer().AsSpan(4 + size * i + pos), value);
            Set(0, Text($"buff{i}"));
            Set(8, empty);
            Set(18, empty);
            Set(43, 1);
            Set(85, 512);
            Set(111, 4);
            Set(116, behaviour);
            Set(124, 1);
            Set(220, 2);
            Set(228, (int)(bytes.Position - start));
            w.Write(7L);
            w.Write(0L);
            w.Write(11L);
            w.Write(0L);
            Set(255, 1);
            Set(289, empty);
        }
        byte[] file = bytes.ToArray();
        string dir = Directory.CreateDirectory(Path.Combine(cache, "dATa")).FullName;
        File.WriteAllBytes(Path.Combine(dir, "buffdefinitions.DATC64"), file);
        return file;
    }

    ClientTable Stock(string path)
    {
        using var db = new SqliteConnection($"Data Source={path};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE BuffDefinitions (_row INTEGER PRIMARY KEY, Id TEXT, __col7 INTEGER, GrantedStats JSON);
            INSERT INTO BuffDefinitions VALUES (0,'sql-fix',3,'[1,2]'),(1,'original',0,'[]');
            """;
        command.ExecuteNonQuery();
        return ClientTable.Load(path, "BuffDefinitions");
    }

    [Fact]
    public void Verified_overlay_keeps_SQL_fixes_and_hydrates_appended_buffs()
    {
        string db = Path.Combine(cache, "client.db");
        var stock = Stock(db);
        byte[] before = File.ReadAllBytes(db);
        string sha = Convert.ToHexStringLower(SHA256.HashData(Buffs()));
        File.WriteAllText(Map, $$$$$$"""
            {"schemaVersion":1,"digest":"pack","tables":{"BuffDefinitions":{"tableSha256":"{{{{{{sha}}}}}}",
            "stockRowCount":2,"mergedRowCount":3,"modifiedRows":[{"rowIndex":1,"columns":["Id"]}],
            "entries":{"buff2":{"rowIndex":2}}}}}
            """);
        MergedContentSnapshot snapshot;
        using (ClientTables.Use(stock)) snapshot = MergedContentLoader.Load(cache)!;
        var previous = Program.Stats;
        try
        {
            snapshot.Apply();
            var table = ClientTables.Table("BuffDefinitions");
            Assert.Equal("sql-fix", table[0].Text("Id"));
            Assert.Equal([1, 2], table[0].Ints("GrantedStats"));
            Assert.Equal("buff1", table[1].Text("Id"));
            // Column-granular merge: row 1 only modified "Id", so stock SQL values on untouched columns remain intact.
            Assert.Empty(table[1].Ints("GrantedStats"));
            Assert.Equal(0, table[1].Int("__col7"));
            Assert.Equal("original", stock[1].Text("Id"));
            Assert.Equal(before, File.ReadAllBytes(db));
            Program.Stats = new();
            BuffRows.LoadGameData();
            var row = BuffRows.Of(BuffRows.Find("buff2"))!;
            Assert.Equal(2, row.Index);
            Assert.True(row.IsRecovery && row.HasU82 && row.Stacks);
            Assert.Equal([8u, 12u], row.GrantedStats);
            Assert.Equal((1, 4, "QuickGuardBuff", 512), (row.MergeMode, row.Limit, row.Behaviour, row.BuffVisualsKey));
            Assert.Equal([0u, 0u], BuffRows.Spec(2, 0, null).Values);
        }
        finally
        {
            ClientTables.ClearOverlay();
            BuffRows.LoadGameData();
            Program.Stats = previous;
        }
    }

    [Theory]
    [InlineData(2, 3, "bad", "tableSha256")]
    [InlineData(2, 3, "0000000000000000000000000000000000000000000000000000000000000000", "SHA-256")]
    [InlineData(2, 3, null, "tableSha256")]
    [InlineData(4, 3, "USE_VALID", "stock row count")]
    [InlineData(2, 4, "USE_VALID", "merged row count")]
    public void Failed_verification_leaves_current_tables_unchanged(int stockRowCount, int mergedRowCount, string? tableSha256, string error)
    {
        string validSha = Convert.ToHexStringLower(SHA256.HashData(Buffs()));
        string? sha = tableSha256 == "USE_VALID" ? validSha : tableSha256;
        File.WriteAllText(Map, JsonSerializer.Serialize(new { schemaVersion = 1, tables = new
        {
            BuffDefinitions = new { stockRowCount, mergedRowCount, tableSha256 = sha }
        }}));
        using var tables = ClientTables.Use(Stock(Path.Combine(cache, "stock.db")));
        var key = ClientTables.CacheKey;
        Assert.Contains(error, Assert.Throws<InvalidDataException>(() => MergedContentLoader.Load(cache)).Message);
        Assert.Same(key, ClientTables.CacheKey);
        Assert.Equal("sql-fix", ClientTables.Table("BuffDefinitions")[0].Text("Id"));
    }

    [Fact]
    public void Legacy_map_logs_full_replacement_and_explicit_empty_edits_keep_stock()
    {
        string sha = Convert.ToHexStringLower(SHA256.HashData(Buffs()));
        using var tables = ClientTables.Use(Stock(Path.Combine(cache, "stock.db")));
        Assert.Null(MergedContentLoader.Load(cache));
        var log = new List<string>();
        File.WriteAllText(Map, $$$$"""{"schemaVersion":1,"tables":{"BuffDefinitions":{"tableSha256":"{{{{sha}}}}"}}}""");
        Assert.Equal("buff0", MergedContentLoader.Load(cache, log: log.Add)!.Tables["BuffDefinitions"][0].Text("Id"));
        Assert.Contains("legacy", Assert.Single(log));
        File.WriteAllText(Map, $$$$"""{"schemaVersion":1,"tables":{"BuffDefinitions":{"tableSha256":"{{{{sha}}}}","modifiedRows":[]}}}""");
        Assert.Equal("sql-fix", MergedContentLoader.Load(cache)!.Tables["BuffDefinitions"][0].Text("Id"));
        File.WriteAllText(Map, $$$$"""{"schemaVersion":1,"tables":{"BuffDefinitions":{"tableSha256":"{{{{sha}}}}","relativePath":"../outside.datc64"}}}""");
        Assert.Throws<InvalidDataException>(() => MergedContentLoader.Load(cache));
        File.WriteAllText(Map, $$$$"""{"schemaVersion":1,"tables":{"BuffDefinitions":{"tableSha256":"{{{{sha}}}}","relativePath":"dATa"}}}""");
        Assert.Throws<InvalidDataException>(() => MergedContentLoader.Load(cache));
        File.WriteAllText(Path.Combine(cache, "notadir"), "x");
        File.WriteAllText(Map, $$$$"""{"schemaVersion":1,"tables":{"BuffDefinitions":{"tableSha256":"{{{{sha}}}}","relativePath":"notadir/BuffDefinitions.datc64"}}}""");
        Assert.Throws<InvalidDataException>(() => MergedContentLoader.Load(cache));
    }

    [Fact]
    public void Exact_case_directory_resolves_alongside_case_variant_and_mixed_bool_int_stock_merges()
    {
        byte[] file = Buffs();
        string sha = Convert.ToHexStringLower(SHA256.HashData(file));
        string exactDir = Directory.CreateDirectory(Path.Combine(cache, "Data")).FullName;
        File.WriteAllBytes(Path.Combine(exactDir, "BuffDefinitions.datc64"), file);
        File.WriteAllText(Map, $$$$$$"""
            {"schemaVersion":1,"digest":"pack","tables":{"BuffDefinitions":{"tableSha256":"{{{{{{sha}}}}}}",
            "relativePath":"Data/BuffDefinitions.datc64","stockRowCount":2,"mergedRowCount":3,
            "modifiedRows":[{"rowIndex":0,"columns":["IsRecovery"]}],"entries":{"buff2":{"rowIndex":2}}}}}
            """);
        // Stock table stores IsRecovery as INTEGER while decoded DAT yields bool (row 0 decoded first -> Kind.Boolean).
        var stock = ClientTable.FromRows("BuffDefinitions",
        [
            new Dictionary<string, object?> { ["Id"] = "s0", ["IsRecovery"] = 0L },
            new Dictionary<string, object?> { ["Id"] = "s1", ["IsRecovery"] = 1L },
        ]);
        using var tables = ClientTables.Use(stock);
        var loaded = MergedContentLoader.Load(cache)!.Tables["BuffDefinitions"];
        Assert.True(loaded[0].Bool("IsRecovery"));
        Assert.True(loaded[1].Bool("IsRecovery"));
        Assert.True(loaded[2].Bool("IsRecovery"));
    }

    [Fact]
    public void Skill_catalog_resolves_both_wide_level_rows_from_real_DAT_files()
    {
        string Levels(string path, int last, int stride)
        {
            var file = new byte[4 + (last + 1) * stride + 8];
            BinaryPrimitives.WriteInt32LittleEndian(file, last + 1);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4 + last * stride + 16), 12);
            file.AsSpan(^8).Fill(0xbb);
            File.WriteAllBytes(Path.Combine(cache, path), file);
            return Convert.ToHexStringLower(SHA256.HashData(file));
        }
        string shaLevels = Levels("levels.datc64", 80600, 120);
        string shaSets = Levels("sets.datc64", 79927, 184);
        File.WriteAllText(Map, $$$$"""
            {"schemaVersion":1,"digest":"pack","tables":{
              "GrantedEffectsPerLevel":{"relativePath":"levels.datc64","tableSha256":"{{{{shaLevels}}}}","mergedRowCount":80601,"modifiedRows":[]},
              "GrantedEffectStatSetsPerLevel":{"relativePath":"sets.datc64","tableSha256":"{{{{shaSets}}}}","mergedRowCount":79928,"modifiedRows":[]}}}
            """);
        MergedContentSnapshot snapshot;
        using (ClientTables.Use()) snapshot = MergedContentLoader.Load(cache)!;
        var effects = ClientTable.FromRows("GrantedEffects", [new Dictionary<string, object?>
            { ["Id"] = "Custom", ["IsSupport"] = false, ["StatSet1"] = 0 }]);
        using var tables = ClientTables.Use(effects, snapshot.Tables["GrantedEffectsPerLevel"], snapshot.Tables["GrantedEffectStatSetsPerLevel"]);
        var skills = new SkillCatalog();
        var skill = skills.Find(1, "Custom", 12)!;
        Assert.Equal(80600u, skill.EffectsPerLevelRow);
        Assert.Equal(79927u, skill.StatSetsPerLevelRow);
        Assert.Equal((0, 12), skills.EffectsPerLevel(80600));
    }
}
