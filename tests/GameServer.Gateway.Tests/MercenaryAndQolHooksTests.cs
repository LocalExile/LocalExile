using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Covers general Mercenary encounter/exile hooks, vendor reveal dispatch, canonical stacking checks,
/// and WorldOutput published-state visibility invariants.</summary>
public sealed class MercenaryAndQolHooksTests
{
    static Player MakePlayer(string owner)
    {
        var league = new LeagueRuntime(
            new League(LeagueCatalog.Standard, LeagueCatalog.Standard, false, false),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { owner });
        return new Player(new(1, "HookCheck", 1000, 1000, 100, 100, null, []), 1, 1) { LeagueModule = league };
    }

    [Fact]
    public void EncounterSpawnRequestTracksBaselineVetoAndExcludedMasks()
    {
        const string owner = "test-merc-spawn-req";
        var player = MakePlayer(owner);
        var req = new EncounterSpawnRequest(player, "mercenary", level: 68, chance: 16, allowed: false);

        Assert.False(req.BaselineAllowed);
        Assert.False(req.Allowed);
        Assert.False(req.Vetoed);
        Assert.Null(req.ExcludedAttributeMasks);

        req.Allowed = true;
        req.Vetoed = true;
        req.ExcludeAttributeMask(1);
        req.ExcludeAttributeMask(2);
        req.ExcludeAttributeMask(1);

        Assert.False(req.BaselineAllowed);
        Assert.True(req.Allowed);
        Assert.True(req.Vetoed);
        Assert.NotNull(req.ExcludedAttributeMasks);
        Assert.Equal([1, 2], req.ExcludedAttributeMasks!.OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task MercenaryEncounterAndExileEventsDispatchAndCleanUp()
    {
        const string owner = "test-merc-hooks";
        var player = MakePlayer(owner);
        var exiled = new List<MercenaryExiledAttribute>();
        MercenaryEncounterInfo? spawnedSeen = null;
        MercenaryDuelOutcome? outcomeSeen = null;

        try
        {
            var info = new MercenaryEncounterInfo(
                "MapWorldsStrand", 3, 12, "StrDex", 3, "Duelist", "Vex the Bold", 72, 250, false, true,
                MercenaryEncounterStage.Talk, "HookCheck");

            using (GameEvents.MercenaryEncounterInspect.Add(owner, _ => info))
            using (GameEvents.MercenaryEncounterAction.Add(owner, req =>
                Task.FromResult<MercenaryEncounterActionResult?>(
                    req.OfferKind == MercenaryEncounterOfferKind.Custom && req.CustomOfferId == "exile"
                        ? MercenaryEncounterActionResult.Accepted
                        : MercenaryEncounterActionResult.Unavailable)))
            using (GameEvents.MercenaryEncounterSpawned.Add(owner, (_, e) => { spawnedSeen = e; return Task.CompletedTask; }))
            using (GameEvents.MercenaryDuelResolved.Add(owner, o => { outcomeSeen = o; return Task.CompletedTask; }))
            using (GameEvents.MercenaryExiledAttributesRead.Add(owner, _ => exiled.ToArray()))
            using (GameEvents.MercenaryExiledAttributesWrite.Add(owner, (_, list) =>
            {
                exiled.Clear();
                exiled.AddRange(list);
                return Task.FromResult(true);
            }))
            {
                Assert.Equal(info, GameEvents.InspectMercenaryEncounter(player));

                var exileRes = await GameEvents.RequestMercenaryEncounterAction(
                    new MercenaryEncounterRequest(player, MercenaryEncounterOfferKind.Custom) { CustomOfferId = "exile" });
                Assert.Equal(MercenaryEncounterActionResult.Accepted, exileRes);

                var otherRes = await GameEvents.RequestMercenaryEncounterAction(
                    new MercenaryEncounterRequest(player, MercenaryEncounterOfferKind.Hire));
                Assert.Equal(MercenaryEncounterActionResult.Unavailable, otherRes);

                await GameEvents.RunMercenaryEncounterSpawned(player, info);
                Assert.Equal(info, spawnedSeen);

                var expectedOutcome = new MercenaryDuelOutcome(
                    player, "MapWorldsStrand", 3, 12, "StrDex", 3, "Duelist", "Vex the Bold", 72,
                    Won: true, MercenaryEncounterOfferKind.Custom, "exile");
                await GameEvents.RunMercenaryDuelResolved(expectedOutcome);
                Assert.Equal(expectedOutcome, outcomeSeen);

                Assert.True(await GameEvents.SetMercenaryExiledAttributes(player,
                    [new MercenaryExiledAttribute(3, 10), new MercenaryExiledAttribute(4, 7)]));
                var readBack = GameEvents.GetMercenaryExiledAttributes(player);
                Assert.Equal(2, readBack.Count);
                Assert.Equal((byte)3, readBack[0].AttributeMask);
                Assert.Equal((byte)10, readBack[0].RemainingEncounters);
            }
        }
        finally
        {
            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
        }

        Assert.Null(GameEvents.InspectMercenaryEncounter(player));
        Assert.Equal(MercenaryEncounterActionResult.Unavailable,
            await GameEvents.RequestMercenaryEncounterAction(new MercenaryEncounterRequest(player, MercenaryEncounterOfferKind.Hire)));
        Assert.Empty(GameEvents.GetMercenaryExiledAttributes(player));
    }

    [Fact]
    public void VendorRevealDispatchesAndPropagatesRefusal()
    {
        const string owner = "test-vendor-reveal";
        var player = MakePlayer(owner);
        var placeholder = new Item(0x11111111, [], 0) { StackSize = 1 };
        var revealed = new Item(0x22222222, [], 0) { StackSize = 1 };

        try
        {
            using (GameEvents.VendorReveal.Add(owner, (_, rewards) => [revealed]))
            {
                var result = GameEvents.RevealVendorRewards(player, [placeholder]);
                Assert.Single(result);
                Assert.Equal(0x22222222u, result[0].TypeHash);
            }

            using (GameEvents.VendorReveal.Add(owner, (_, _) => throw new InvalidOperationException("Cannot reveal")))
            {
                var ex = Assert.Throws<InvalidOperationException>(() => GameEvents.RevealVendorRewards(player, [placeholder]));
                Assert.Equal("Cannot reveal", ex.Message);
            }
        }
        finally
        {
            GameEventOwners.Release(owner, GameEventOwners.ModuleRank);
        }

        var unchanged = GameEvents.RevealVendorRewards(player, [placeholder]);
        Assert.Single(unchanged);
        Assert.Equal(0x11111111u, unchanged[0].TypeHash);
    }

    [Fact]
    public void CanStackTogetherEnforcesCanonicalMetadataAndNoteRules()
    {
        var plainA = new Item(0xABCD0001, [], 0) { StackSize = 5 };
        var plainB = new Item(0xABCD0001, [], 0) { StackSize = 3 };
        var differentType = new Item(0xABCD0002, [], 0) { StackSize = 3 };
        var notedA = plainA with { Note = "~price 1 chaos" };
        var notedSame = plainB with { Note = "~price 1 chaos" };
        var notedDifferent = plainB with { Note = "~price 2 chaos" };
        var stolenA = plainA.WithStolen(true);
        var stolenB = plainB.WithStolen(true);
        var withContent = plainA with { ContentData = new Dictionary<string, string> { ["custom"] = "1" } };
        var withSocketGem = plainA with { Sockets = [new ItemSocket(SocketColour.Red, new Item(0x99990001, [], 0))] };

        Assert.True(PlayerInventories.CanStackTogether(plainA, plainB));
        Assert.False(PlayerInventories.CanStackTogether(plainA, differentType));
        Assert.True(PlayerInventories.CanStackTogether(notedA, plainB));
        Assert.True(PlayerInventories.CanStackTogether(notedA, notedSame));
        Assert.False(PlayerInventories.CanStackTogether(notedA, notedDifferent));
        Assert.Equal("~price 1 chaos", PlayerInventories.CombineStackNotes(notedA.Note, plainB.Note));
        Assert.Equal("~price 1 chaos", PlayerInventories.CombineStackNotes(plainB.Note, notedA.Note));
        Assert.False(PlayerInventories.CanStackTogether(plainA, stolenA));
        Assert.True(PlayerInventories.CanStackTogether(stolenA, stolenB));
        Assert.False(PlayerInventories.CanStackTogether(plainA, withContent));
        Assert.False(PlayerInventories.CanStackTogether(plainA, withSocketGem));
    }

    [Fact]
    public void WorldOutputIsPublishedRejectsPlaceholdersAndPendingCreates()
    {
        var output = new WorldOutput();

        // Placeholder inserted by PublishedObject before a real create is NOT published.
        _ = output.PublishedObject(100);
        Assert.True(output.Has(100));
        Assert.False(output.IsPublished(100));

        // Reserved birth before Admit/Written is NOT published.
        var created = output.NewObject(101);
        Assert.True(output.Has(101));
        Assert.False(output.IsPublished(101));

        // Admitted but not yet written is still NOT published.
        var admission = new WorldAdmission(output, [created]);
        byte[] createBytes = [0x02, 0xbb, 0, 0, 0, 101, 0xff, 0xff, 0xff, 0xff, 0, 0];
        var batch = new OutputBatch([OutputRecord.Create(created, WorldOrder.Last, createBytes, null)]);
        _ = output.Admit(batch, admission, framed: false);
        Assert.False(output.IsPublished(101));

        // Existing established object IS published.
        _ = output.ExistingObject(102);
        Assert.True(output.IsPublished(102));

        // Once written, admitted object becomes published.
        output.Written([created], [], frameEnded: false);
        Assert.True(output.IsPublished(101));
    }

    [Fact]
    public void ConnectionTracksPerViewerSharedAreaCreatesHidesAndRemovals()
    {
        const uint id = 500;
        var player = MakePlayer("test-conn-pub");
        var conn = player.Connection;

        Assert.False(conn.IsAreaObjectPublished(id));
        Assert.True(conn.TakeAreaRecord(new AreaDelta.Record(id, [0x02, 0xbb], null, WorldOrder.Last, AreaDelta.Kind.Create)));
        Assert.True(conn.IsAreaObjectPublished(id));

        // Hiding from this viewer retires only this connection's visibility.
        Assert.True(conn.TakeAreaRecord(new AreaDelta.Record(id, [0x02, 0xbd], null, WorldOrder.Last, AreaDelta.Kind.Hide, Only: player)));
        Assert.False(conn.IsAreaObjectPublished(id));

        // Restoring with a viewer-specific Create makes it visible again.
        Assert.True(conn.TakeAreaRecord(new AreaDelta.Record(id, [0x02, 0xbb], null, WorldOrder.Last, AreaDelta.Kind.Create, Only: player)));
        Assert.True(conn.IsAreaObjectPublished(id));

        // Real removal clears visibility.
        Assert.True(conn.TakeAreaRecord(new AreaDelta.Record(id, [0x02, 0xbd], null, WorldOrder.Last, AreaDelta.Kind.Remove)));
        Assert.False(conn.IsAreaObjectPublished(id));
    }
}
