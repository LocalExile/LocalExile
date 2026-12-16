namespace GameServer.Core.Tests;

[CollectionDefinition("Overlay", DisableParallelization = true)]
public class OverlayCollection;

[Collection("Overlay")]
public class ClientOverlayTests
{
    [Fact]
    public void Publication_owns_the_dictionary_and_keeps_async_overrides_isolated()
    {
        const string name = "TestOverlayTable";
        object original = ClientTables.CacheKey;
        var table = TestTables.Rows(name, """[{"Value":12}]""");
        var tables = new Dictionary<string, ClientTable> { [name] = table };
        try
        {
            ClientTables.ApplyOverlay(tables, table);
            var first = ClientTables.CacheKey;
            Assert.NotSame(original, first);
            Assert.Same(table, ClientTables.OverlayIdentity);
            Assert.Contains(name, ClientTables.Names);
            using (ClientTables.Use(TestTables.Rows(name, """[{"Value":4}]""")))
            {
                var key = ClientTables.CacheKey;
                ClientTables.ApplyOverlay(tables, table);
                Assert.Same(key, ClientTables.CacheKey);
                Assert.Equal(4, ClientTables.Table(name)[0].Int("Value"));
                Assert.Null(ClientTables.OverlayIdentity);
            }
            tables.Clear();
            var second = ClientTables.CacheKey;
            Assert.NotSame(first, second);
            // Republishing with the same identity still yields a fresh CacheKey.
            ClientTables.ApplyOverlay(new Dictionary<string, ClientTable> { [name] = table }, table);
            Assert.NotSame(second, ClientTables.CacheKey);
            Assert.Same(table, ClientTables.TableOrNull(name));
            Assert.Null(ClientTables.StockTableOrNull(name));
        }
        finally { ClientTables.ClearOverlay(); }
        Assert.Same(original, ClientTables.CacheKey);
        Assert.False(ClientTables.Has(name));
    }
}
