using System.Collections.Immutable;
using GameServer.Core.Accounts;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class QuantitiesRuntimeTests : IDisposable
{
    static readonly string[] TwoInputs = ["a", "b"];
    static readonly string[] WrongInputs = ["different_a", "different_b"];

    public QuantitiesRuntimeTests() => Quantities.Reset();

    public void Dispose() => Quantities.Reset();

    [Fact]
    public void Load_Set_Reset_Version_and_Changed_event_track_active_overrides()
    {
        Assert.False(Quantities.HasOverrides);
        int events = 0;
        Quantities.Changed.Add("test_owner", () => events++);
        try
        {
            int v0 = Quantities.Version;
            Quantities.Load(new Dictionary<string, string>
            {
                ["q1"] = "a + b",
                ["q_code"] = "code",
                ["q_blank"] = "  ",
            });
            Assert.True(Quantities.HasOverrides);
            Assert.True(Quantities.Version > v0);
            Assert.Equal(1, events);
            Assert.True(Quantities.Active("q1"));
            Assert.False(Quantities.Active("q_code"));
            Assert.Equal("a + b", Quantities.Text("q1"));
            Assert.Null(Quantities.Text("q_code"));

            int v1 = Quantities.Version;
            Quantities.Set("q1", "a * b");
            Assert.True(Quantities.Version > v1);
            Assert.Equal(2, events);
            Assert.Equal(20m, Quantities.Of("q1", 0m, TwoInputs, [4m, 5m]));

            // Clearing via "code" restores _rows value if present, or removes if _set only
            Quantities.Set("q2", "a - b");
            Assert.Equal(3m, Quantities.Of("q2", 99m, TwoInputs, [8m, 5m]));
            Quantities.Set("q2", "code");
            Assert.False(Quantities.Active("q2"));
            Assert.Equal(99m, Quantities.Of("q2", 99m, TwoInputs, [8m, 5m]));

            // Reverting Set on q1 falls back to _rows ("a + b")
            Quantities.Set("q1", null);
            Assert.Equal(9m, Quantities.Of("q1", 0m, TwoInputs, [4m, 5m]));

            Quantities.Reset();
            Assert.False(Quantities.HasOverrides);
            Assert.False(CoreQuantities.HasOverrides);
            Assert.Null(Quantities.Text("q1"));
        }
        finally
        {
            GameEventOwners.Release("test_owner", GameEventOwners.ModuleRank);
        }
    }

    [Fact]
    public void Validate_checks_syntax_and_skips_code_and_whitespace()
    {
        Quantities.Validate(new Dictionary<string, string>
        {
            ["ok"] = "max(0, a + b)",
            ["retail"] = "code",
            ["blank"] = "",
        });

        var ex = Assert.Throws<FormatException>(() => Quantities.Validate(new Dictionary<string, string>
        {
            ["broken_row"] = "1 + * 2",
        }));
        Assert.Contains("broken_row", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SetScoped_precedence_league_isolation_and_owner_release_work()
    {
        Quantities.Load(new Dictionary<string, string>
        {
            ["x"] = "10",
            ["y"] = "20",
        });

        var leagueA = new LeagueRuntime(new League("LeagueA", "Standard", false, false), ImmutableHashSet.Create("ModOnlyA"));
        var leagueB = new LeagueRuntime(new League("LeagueB", "Standard", false, false), ImmutableHashSet<string>.Empty);

        using (Quantities.SetScoped(new Dictionary<string, string> { ["x"] = "100", ["y"] = "code" }))
        {
            Assert.Equal(100d, Quantities.Constant("x", 1d, leagueA));
            Assert.Equal(1d, Quantities.Constant("y", 1d, leagueA)); // "code" suppresses loaded table row
        }

        // Restored after dispose
        Assert.Equal(10d, Quantities.Constant("x", 1d, leagueA));
        Assert.Equal(20d, Quantities.Constant("y", 1d, leagueA));

        // Owner-scoped overlay applies only to matching league/module and releases on GameEventOwners.Release
        Quantities.SetScoped("ModOnlyA", new Dictionary<string, string> { ["x"] = "777" });
        Assert.Equal(777d, Quantities.Constant("x", 1d, leagueA));
        Assert.Equal(10d, Quantities.Constant("x", 1d, leagueB));
        Assert.Equal(10d, Quantities.Constant("x", 1d, LeagueRuntime.Standard));

        GameEventOwners.Release("ModOnlyA", GameEventOwners.RankOf("ModOnlyA"));
        Assert.Equal(10d, Quantities.Constant("x", 1d, leagueA));
    }

    [Fact]
    public void Invalid_NaN_overflow_or_mismatched_inputs_fall_back_safely_to_code()
    {
        Quantities.Set("bad_expr", "not valid (");
        Assert.Equal(42m, Quantities.Of("bad_expr", 42m, TwoInputs, [1m, 2m]));
        Assert.Equal(42d, Quantities.OfDouble("bad_expr", 42d, TwoInputs, [1d, 2d]));

        Quantities.Set("nan_expr", "pow(-2, 0.5)");
        Assert.Equal(7.5d, Quantities.OfDouble("nan_expr", 7.5d, TwoInputs, [1d, 2d]));
        Assert.Equal(7.5d, Quantities.Constant("nan_expr", 7.5d));

        Quantities.Set("overflow_expr", "a * 100000000000000000000000000");
        Assert.Equal(123m, Quantities.Of("overflow_expr", 123m, TwoInputs, [1000000000000000m, 0m]));

        // Formula compiled with a+b returns null for WrongInputs because names must match
        Quantities.Set("sum_ab", "a + b");
        var compiled = Quantities.For("sum_ab", TwoInputs, inDoubles: false);
        Assert.NotNull(compiled);
        Assert.Equal(15m, Quantities.Run(compiled, 99m, [7m, 8m]));
        Assert.Null(Quantities.For("sum_ab", WrongInputs, inDoubles: false));
    }
}
