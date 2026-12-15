using System.Globalization;

namespace GameServer.Gateway.Tests;

public sealed class FormulaEngineTests
{
    static readonly string[] XyNames = ["code", "x", "y"];
    static readonly string[] AbcNames = ["code", "a", "b", "c"];

    [Fact]
    public void Arithmetic_precedence_associativity_and_unary_operators_match_in_decimal_and_double()
    {
        var cases = new (string Expr, decimal A, decimal B, decimal C, decimal Expected)[]
        {
            ("1 + 2 * 3 - 4 / 2", 0m, 0m, 0m, 5m),
            ("(1 + 2) * (3 - 4) / 2", 0m, 0m, 0m, -1.5m),
            ("10 - 3 - 2", 0m, 0m, 0m, 5m),
            ("24 / 3 / 2", 0m, 0m, 0m, 4m),
            ("17 % 5 + 1", 0m, 0m, 0m, 3m),
            ("-a + b * (-c)", 3m, 4m, 5m, -23m),
            ("!0 + !5 + !(a == 3)", 3m, 0m, 0m, 1m),
            ("a < b && b <= c || c == 0 ? a + b : c - a", 2m, 5m, 10m, 7m),
            ("a != b ? (b > c ? 10 : 20) : 30", 1m, 2m, 3m, 20m),
            ("a >= 5 || b > 10 ? 1 : 0", 5m, 0m, 0m, 1m),
        };

        foreach (var (expr, a, b, c, expected) in cases)
        {
            var decFormula = Formula.Compile(expr, AbcNames, inDoubles: false);
            var dblFormula = Formula.Compile(expr, AbcNames, inDoubles: true);
            Assert.False(decFormula.IsDouble);
            Assert.True(dblFormula.IsDouble);
            Assert.Equal(expected, decFormula.Run([0m, a, b, c]));
            Assert.Equal((double)expected, dblFormula.RunDouble([0d, (double)a, (double)b, (double)c]), 10);
        }
    }

    [Fact]
    public void Builtin_functions_and_edge_cases_match_decimal_and_double_semantics()
    {
        static decimal EvalDec(string expr, decimal x = 0m, decimal y = 0m) =>
            Formula.Compile(expr, XyNames, inDoubles: false).Run([0m, x, y]);
        static double EvalDbl(string expr, double x = 0d, double y = 0d) =>
            Formula.Compile(expr, XyNames, inDoubles: true).RunDouble([0d, x, y]);

        Assert.Equal(-3m, EvalDec("floor(x)", -2.1m));
        Assert.Equal(-2m, EvalDec("ceil(x)", -2.9m));
        Assert.Equal(-2m, EvalDec("trunc(x)", -2.9m));
        Assert.Equal(-3m, EvalDec("round(x)", -2.5m));
        Assert.Equal(-2m, EvalDec("round_even(x)", -2.5m));
        Assert.Equal(2m, EvalDec("round_even(x)", 2.5m));
        Assert.Equal(3m, EvalDec("round(x)", 2.5m));
        Assert.Equal(4.25m, EvalDec("abs(x)", -4.25m));
        Assert.Equal(1m, EvalDec("min(5, x, 3, y)", 1m, 9m));
        Assert.Equal(9m, EvalDec("max(5, x, 3, y)", 1m, 9m));
        Assert.Equal(10m, EvalDec("clamp(x, 10, 5)", 7m)); // high < low snaps to low (Math.Max(low, high))
        Assert.Equal(10m, EvalDec("clamp(x, 10, 20)", 2m));
        Assert.Equal(20m, EvalDec("clamp(x, 10, 20)", 99m));
        Assert.Equal(8m, EvalDec("pow(2, 3)"));
        Assert.Equal(5m, EvalDec("sqrt(25)"));
        Assert.Equal(0m, EvalDec("sqrt(-9)"));
        Assert.Equal(0m, EvalDec("sqrt(0)"));
        Assert.Equal(2m, EvalDec("log10(100)"));
        Assert.Equal(0m, EvalDec("log10(0)"));
        Assert.Equal(0m, EvalDec("log10(-5)"));
        Assert.Equal(0m, EvalDec("ln(0)"));
        Assert.Equal(0m, EvalDec("ln(-1)"));
        Assert.Equal(3m, EvalDec("cbrt(27)"));
        Assert.Equal(-2m, EvalDec("cbrt(-8)"));
        Assert.Equal(2.718281828459045, (double)EvalDec("pow(2.718281828459045, 1)"), 12);
        Assert.Equal(1.0, (double)EvalDec("ln(2.718281828459045)"), 12);
        Assert.Equal((double)(float)1.123456789m, (double)EvalDec("float32(1.123456789)"), 6);
        Assert.Equal(0m, EvalDec("x / y", 10m, 0m));
        Assert.Equal(0m, EvalDec("x % y", 10m, 0m));
        Assert.Equal(0m, EvalDec("safe_div(x, y)", 10m, 0m));
        Assert.Equal(2.5m, EvalDec("safe_div(x, y)", 10m, 4m));

        Assert.Equal(-3d, EvalDbl("floor(x)", -2.1d));
        Assert.Equal(-2d, EvalDbl("ceil(x)", -2.9d));
        Assert.Equal(-2d, EvalDbl("trunc(x)", -2.9d));
        Assert.Equal(3d, EvalDbl("round(x)", 2.5d));
        Assert.Equal(2d, EvalDbl("round_even(x)", 2.5d));
        Assert.Equal(Math.Log(10d), EvalDbl("ln(10)"), 12);
        Assert.Equal(Math.Log10(1000d), EvalDbl("log10(1000)"), 12);
        Assert.Equal(0d, EvalDbl("sqrt(-4)"));
        Assert.Equal(3d, EvalDbl("cbrt(27)"), 12);
        Assert.Equal(-2d, EvalDbl("cbrt(-8)"), 12);
        Assert.Equal(0d, EvalDbl("ln(-4)"));
        Assert.Equal(0d, EvalDbl("log10(0)"));
        Assert.Equal(0d, EvalDbl("safe_div(x, y)", 10d, 0d));
        Assert.Equal((double)(float)1.123456789d, EvalDbl("float32(1.123456789)"), 12);
    }

    [Fact]
    public void Cross_mode_conversion_and_dotted_names_work()
    {
        var names = new[] { "code", "foo.bar_baz" };
        var dec = Formula.Compile("foo.bar_baz * 2 + code", names, inDoubles: false);
        Assert.Equal(11d, dec.RunDouble([3d, 4d]), 10);

        var dbl = Formula.Compile("foo.bar_baz * 2 + code", names, inDoubles: true);
        Assert.Equal(11m, dbl.Run([3m, 4m]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1 +")]
    [InlineData("(1 + 2")]
    [InlineData("1 + 2)")]
    [InlineData("1 ? 2")]
    [InlineData("unknown_var + 1")]
    [InlineData("bogus_fn(1)")]
    [InlineData("floor()")]
    [InlineData("floor(1, 2)")]
    [InlineData("clamp(1, 2)")]
    [InlineData("min()")]
    [InlineData("safe_div(1)")]
    [InlineData("1.2.3")]
    [InlineData("1234567890123456789012345678901234567890")]
    [InlineData("1 2")]
    public void Invalid_expressions_throw_FormatException(string bad)
    {
        Assert.Throws<FormatException>(() => Formula.Compile(bad, XyNames));
    }

    [Fact]
    public void Limits_and_ValidateSyntax_reject_excessive_length_depth_and_nodes()
    {
        Assert.Throws<FormatException>(() => Formula.ValidateSyntax("1 +"));
        var prefixed = Assert.Throws<FormatException>(() => Formula.ValidateSyntax("1 +", "sample_id"));
        Assert.Contains("fx_quantities.sample_id:", prefixed.Message, StringComparison.Ordinal);

        // Exceeds MaxTextLength (4096)
        string tooLong = string.Join(" + ", Enumerable.Repeat("1", 1200));
        Assert.True(tooLong.Length > 4096);
        Assert.Throws<FormatException>(() => Formula.Compile(tooLong, XyNames));
        Assert.Throws<FormatException>(() => Formula.ValidateSyntax(tooLong));

        // Exceeds MaxParseDepth (64)
        string tooDeep = new string('(', 70) + "1" + new string(')', 70);
        Assert.Throws<FormatException>(() => Formula.Compile(tooDeep, XyNames));
        Assert.Throws<FormatException>(() => Formula.ValidateSyntax(tooDeep));

        // Exceeds MaxNodes (512) while staying <= 4096 chars
        string tooManyNodes = string.Join("+", Enumerable.Repeat("x", 300));
        Assert.True(tooManyNodes.Length <= 4096);
        Assert.Throws<FormatException>(() => Formula.Compile(tooManyNodes, XyNames));
        Assert.Throws<FormatException>(() => Formula.ValidateSyntax(tooManyNodes));

        // ValidateSyntax permits arbitrary identifier names without binding them
        Formula.ValidateSyntax("any_future_stat + foo.bar * 2");
    }

    [Fact]
    public void Logical_operators_short_circuit_and_return_zero_or_one()
    {
        var f = Formula.Compile("a && b", AbcNames, inDoubles: false);
        Assert.Equal(1m, f.Run([0m, 5m, -2m, 0m]));
        Assert.Equal(0m, f.Run([0m, 5m, 0m, 0m]));
        Assert.Equal(0m, f.Run([0m, 0m, 5m, 0m]));

        var g = Formula.Compile("a || b", AbcNames, inDoubles: false);
        Assert.Equal(1m, g.Run([0m, 0m, -2m, 0m]));
        Assert.Equal(0m, g.Run([0m, 0m, 0m, 0m]));

        Assert.Equal(decimal.One, decimal.Parse("1", CultureInfo.InvariantCulture));
    }
}
