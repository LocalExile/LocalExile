namespace GameServer.Gateway.Tests;

public class ContentRowMapTests
{
    [Fact]
    public void Legacy_schema_one_only_narrows_rows_on_request()
    {
        var map = ContentRowMap.Parse("""
            {"schemaVersion":1,"tables":{"GrantedEffectsPerLevel":{"entries":{
              "a":{"rowIndex":80600},"b":{"rowIndex":80601},"c":{"rowIndex":65535,"hash16":65535},
              "d":{"rowIndex":2147483647,"hash32":4294967295}}}}}
            """);
        Assert.True(map.HasGameplayContent);
        Assert.Null(map.GameplayDigest);
        Assert.Empty(map.Mods);
        const string table = "GrantedEffectsPerLevel";
        Assert.True(map.TryFind(table, "a", out var entry));
        Assert.Equal(80600, entry.RowIndex);
        Assert.Equal(80601u, map.RequireUInt32Row(table, "b"));
        Assert.False(map.TryGetUInt16Row(table, "a", out _));
        Assert.Throws<InvalidDataException>(() => map.RequireUInt16Row(table, "b"));
        Assert.Equal(ushort.MaxValue, map.RequireUInt16Row(table, "c"));
        Assert.Equal(uint.MaxValue, map.Find(table, "d")!.Hash32);
        Assert.Throws<InvalidDataException>(() => map.RequireUInt32Row(table, "missing"));
        Assert.Throws<InvalidDataException>(() => ContentRowMap.Parse("""{"schemaVersion":2}"""));
        Assert.Throws<InvalidDataException>(() => ContentRowMap.Parse(
            """{"schemaVersion":1,"tables":{"A":{"entries":{"k":{"rowIndex":-1}}}}}"""));
    }

    [Fact]
    public void Optional_metadata_and_modified_rows_are_retained()
    {
        var map = ContentRowMap.Parse("""
            {"schemaVersion":1,"digest":"all","gameplayDigest":"game","cosmeticDigest":"cos","areaRowsDigest":"area",
            "clientBuild":"327984","schemaFingerprint":"schema","mods":["m"],"generatedOverlays":[{"virtualPath":"Metadata/StatDescriptions/a.txt","sha256":"hash"}],
            "tables":{"BuffDefinitions":{"stockRowCount":2,"mergedRowCount":2,"tableSha256":"sha","relativePath":"data/b.datc64",
            "modifiedRows":[{"modId":"m","rowIndex":1,"key":"a","columns":["Id"]}]}}}
            """);
        Assert.Equal(("all", "game", "cos", "area"), (map.Digest, map.GameplayDigest, map.CosmeticDigest, map.AreaRowsDigest));
        Assert.Equal(("327984", "schema"), (map.ClientBuild, map.SchemaFingerprint));
        Assert.Equal("m", Assert.Single(map.Mods));
        Assert.Equal("Metadata/StatDescriptions/a.txt", Assert.Single(map.GeneratedOverlays).VirtualPath);
        Assert.Equal("hash", Assert.Single(map.GeneratedOverlays).Sha256);
        var table = map.Tables["BuffDefinitions"];
        Assert.Equal((2, 2, "sha", "data/b.datc64"), (table.StockRowCount, table.MergedRowCount, table.TableSha256, table.RelativePath));
        var edit = Assert.Single(table.ModifiedRows);
        Assert.Equal(("m", 1, "a", "Id"), (edit.ModId, edit.RowIndex, edit.Key, Assert.Single(edit.Columns)));
        Assert.False(ContentRowMap.Parse("""{"schemaVersion":1,"cosmeticDigest":"loose","tables":{"ClientStrings":{"stockRowCount":1,"mergedRowCount":2,"entries":{"c":{"rowIndex":1}}}}}""").HasGameplayContent);
    }
}
