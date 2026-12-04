using System.Buffers.Binary;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests;

public sealed class AtlasExpansionHookTests : IDisposable
{
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    [Fact]
    public void Atlas_extra_points_spent_deducts_from_atlas_slots_per_preset()
    {
        var catalog = new ItemCatalog("data");
        TestEnvironment.OpenOwnSaves("atlasexp");
        string account = "AtlasExp" + Guid.NewGuid().ToString("N");
        string personalKey = AccountStash.Key(account, "Standard");
        var standard = LeagueCatalog.FromFolder("Leagues").Find("Standard")!;
        var player = new Player(new(ushort.MaxValue, "AtlasExpTest", 128, 128, 32, 32, null, []), 0, 1)
        {
            Character = { Account = account, Name = account, League = "Standard", AtlasPassivePoints = 40 },
            LeagueModule = new LeagueRuntime(standard, ServerLeagues.ModulesOf(standard)),
        };

        // Preset 0 has 12 expansion points spent; preset 1 has 0; preset 2 has 10.
        using var hook = GameEvents.AtlasExtraPointsSpent.Add("Game", (_, preset) => preset switch
        {
            0 => 12,
            2 => 10,
            _ => 0,
        });
        try
        {
            static ushort PointsIn(byte[] slotsMsg) =>
                BinaryPrimitives.ReadUInt16BigEndian(slotsMsg.AsSpan(4, 2));

            Assert.Equal(28, PointsIn(Game.AtlasSlots(player, 0))); // 40 - 12
            Assert.Equal(40, PointsIn(Game.AtlasSlots(player, 1))); // 40 - 0
            Assert.Equal(30, PointsIn(Game.AtlasSlots(player, 2))); // 40 - 10
        }
        finally
        {
            PlayerInventories.Forget(account);
            AccountStash.Forget(personalKey);
        }
    }

    [Fact]
    public void League_mod_override_enables_listed_mod_area_stats_outside_its_league_when_predicate_matches()
    {
        var standard = LeagueCatalog.FromFolder("Leagues").Find("Standard")!;
        var runtime = new LeagueRuntime(standard, ServerLeagues.ModulesOf(standard));
        // Simulate a listed league mod (LeagueModRank) not listed in Standard's modules.
        const string fakeListedMod = "fake_listed_crucible_test";
        bool allow = false;

        // Registering an override for fakeListedMod does not activate it unless the predicate returns true.
        using var ov = GameEventOwners.RegisterLeagueModOverride(fakeListedMod, (_, _, req) => allow && req?.Area == 0x1234);
        Assert.False(GameEventOwners.IsLeagueModAllowed(fakeListedMod, runtime, null, new AreaStatsRequest("Exile", "Standard", 0x1234, null)));

        allow = true;
        Assert.True(GameEventOwners.IsLeagueModAllowed(fakeListedMod, runtime, null, new AreaStatsRequest("Exile", "Standard", 0x1234, null)));
        Assert.False(GameEventOwners.IsLeagueModAllowed(fakeListedMod, runtime, null, new AreaStatsRequest("Exile", "Standard", 0x9999, null)));
    }
}
