using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

/// <summary>/stash_add's primitive: tabs are appended at the end, named uniquely, and the header is saved so a reload
/// of the account shows them. A map tab's hidden pages are children and must not count as tabs the player sees.</summary>
public class StashAddTabsTests : IDisposable
{
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    static AccountStash Open(ItemCatalog catalog, string account)
    {
        TestEnvironment.OpenOwnSaves("stashadd");
        return AccountStash.For(account, catalog);
    }

    [Fact]
    public void Appended_tabs_are_unique_and_survive_a_reload()
    {
        var catalog = new ItemCatalog("data");
        string account = "StashAdd" + Guid.NewGuid().ToString("N");
        var stash = Open(catalog, account);
        int roots = stash.VisibleCount;
        stash.EnsureMapChildren();   // 191 hidden pages of the starter map tab, beside the unique collection's categories
        int hidden = stash.Count - roots;
        Assert.True(hidden >= 191);
        Assert.Equal(roots, stash.VisibleCount);

        var first = stash.AddTabs(7, 2, "Quad", 0x8a, 0x2b, 0xe2);
        var second = stash.AddTabs(7, 1, "Quad", 0x8a, 0x2b, 0xe2);
        Assert.Equal(new[] { roots + hidden, roots + hidden + 1 }, first);
        Assert.Equal(new[] { roots + hidden + 2 }, second);
        Assert.Equal(roots + 3, stash.VisibleCount);
        Assert.All(first.Concat(second), i => Assert.Equal((byte)7, stash.TabType(i)));
        var names = Enumerable.Range(roots + hidden, 3).Select(stash.NameOf).ToArray();
        Assert.Equal(3, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, n => Assert.StartsWith("Quad ", n));

        // The stash was loaded before the session pinned it. A gold change must preserve queued tab metadata.
        Saves.PinSession(account, account, null);
        try
        {
            stash.SetLastTab(first[0]);
            stash.AddGold(10);
            Saves.FlushSession(account, account, null);
            var saved = SaveRows.LoadStash(Saves.Db, account)!;
            Assert.Equal((first[0], 10u), (saved.LastTab, saved.Gold));

            // A later gold-only checkpoint leaves the header alone and can be retried after a rollback.
            Assert.Equal(6u, stash.TrySpendGold(4));
            Assert.Throws<InvalidOperationException>(() => Saves.Atomically(() =>
            {
                using var guard = Saves.Db.Command("CREATE TEMP TRIGGER keep_tab_metadata BEFORE UPDATE OF last_tab ON stash_saves BEGIN SELECT RAISE(ABORT, 'unexpected full header'); END");
                guard.ExecuteNonQuery();
                Saves.FlushSession(account, account, null);
                Assert.Equal(6u, SaveRows.LoadStash(Saves.Db, account)!.Gold);
                throw new InvalidOperationException("undo checkpoint");
            }));
            Assert.Equal(10u, SaveRows.LoadStash(Saves.Db, account)!.Gold);
            Saves.FlushSession(account, account, null);
            Assert.Equal(6u, SaveRows.LoadStash(Saves.Db, account)!.Gold);

            // Reserving a stash item ID waits for the next save, including a gold change.
            uint reserved = stash.NewItemId();
            stash.AddGold(1);
            Saves.FlushSession(account, account, null);
            Assert.Equal(reserved + 1, SaveRows.LoadStash(Saves.Db, account)!.NextItemId);
        }
        finally { Saves.UnpinAndFlushSession(account, account, null); }

        // Persist wrote the header: a reload of the same account shows the same tabs and names.
        AccountStash.Forget(account);
        var reloaded = AccountStash.For(account, catalog);
        Assert.Equal((first[0], 7u), (reloaded.LastTab, reloaded.Gold));
        Assert.Equal(roots + 3, reloaded.VisibleCount);
        Assert.Equal(names, Enumerable.Range(roots + hidden, 3).Select(reloaded.NameOf).ToArray());

        Assert.Throws<ArgumentOutOfRangeException>(() => reloaded.AddTabs(99, 1, "Quad", 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => reloaded.AddTabs(0, 0, "Quad", 0, 0, 0));
    }
}
