using System.Globalization;

/// <summary>
/// A formula written in a table row, compiled once and worked out in decimals (the pool code's own arithmetic, so a
/// formula can match it to the last unit). The language: numbers; names (letters, digits, underscores and dots);
/// <c>+ - * / %</c>; <c>&lt; &lt;= &gt; &gt;= == !=</c>; <c>&amp;&amp; || !</c>; <c>a ? b : c</c>; parentheses; and
/// <c>floor ceil trunc round abs min max clamp(x, low, high) pow(x, n)</c>. A comparison or <c>!</c> gives 1 or 0, and any
/// number other than 0 is true. The names a formula may use are the ones its quantity hands over (<see cref="Quantities"/>):
/// a name nobody hands over is refused when the formula is compiled.
/// </summary>
public sealed class Formula
{
    readonly Func<decimal[], decimal> run;

    public string Text { get; }
    /// <summary>The names the formula reads, in the order <see cref="Run"/> takes their values.</summary>
    public IReadOnlyList<string> Names { get; }

    Formula(string text, IReadOnlyList<string> names, Func<decimal[], decimal> run) { Text = text; Names = names; this.run = run; }

    /// <summary>Works it out; <paramref name="values"/> in the order of the names the formula was compiled with.</summary>
    public decimal Run(decimal[] values) => run(values);

    /// <summary>Compiles <paramref name="text"/> for the inputs <paramref name="names"/>; throws a FormatException that
    /// says what is wrong and where.</summary>
    public static Formula Compile(string text, IReadOnlyList<string> names)
    {
        var parser = new Parser(text, names);
        var body = parser.Expression();
        parser.End();
        return new(text, names, body);
    }

    sealed class Parser(string text, IReadOnlyList<string> names)
    {
        int at;

        void Skip() { while (at < text.Length && char.IsWhiteSpace(text[at])) at++; }

        bool Take(string token)
        {
            Skip();
            if (string.CompareOrdinal(text, at, token, 0, token.Length) != 0) return false;
            // "<" must not take the first sign of "<=", nor "=" of "==" ...
            if (token.Length == 1 && at + 1 < text.Length && "<>=!&|".Contains(token[0]) && text[at + 1] == '=' && token[0] != '=') return false;
            at += token.Length;
            return true;
        }

        FormatException Wrong(string what) => new($"formula \"{text}\": {what} at {at + 1}");

        public void End() { Skip(); if (at != text.Length) throw Wrong("unexpected text"); }

        public Func<decimal[], decimal> Expression()
        {
            var condition = Or();
            if (!Take("?")) return condition;
            var yes = Expression();
            if (!Take(":")) throw Wrong("\":\" expected");
            var no = Expression();
            return v => condition(v) != 0 ? yes(v) : no(v);
        }

        Func<decimal[], decimal> Or()
        {
            var left = And();
            while (Take("||")) { var l = left; var r = And(); left = v => l(v) != 0 || r(v) != 0 ? 1 : 0; }
            return left;
        }

        Func<decimal[], decimal> And()
        {
            var left = Compare();
            while (Take("&&")) { var l = left; var r = Compare(); left = v => l(v) != 0 && r(v) != 0 ? 1 : 0; }
            return left;
        }

        Func<decimal[], decimal> Compare()
        {
            var left = Sum();
            while (true)
            {
                var l = left;
                if (Take("<=")) { var r = Sum(); left = v => l(v) <= r(v) ? 1 : 0; }
                else if (Take(">=")) { var r = Sum(); left = v => l(v) >= r(v) ? 1 : 0; }
                else if (Take("==")) { var r = Sum(); left = v => l(v) == r(v) ? 1 : 0; }
                else if (Take("!=")) { var r = Sum(); left = v => l(v) != r(v) ? 1 : 0; }
                else if (Take("<")) { var r = Sum(); left = v => l(v) < r(v) ? 1 : 0; }
                else if (Take(">")) { var r = Sum(); left = v => l(v) > r(v) ? 1 : 0; }
                else return left;
            }
        }

        Func<decimal[], decimal> Sum()
        {
            var left = Product();
            while (true)
            {
                var l = left;
                if (Take("+")) { var r = Product(); left = v => l(v) + r(v); }
                else if (Take("-")) { var r = Product(); left = v => l(v) - r(v); }
                else return left;
            }
        }

        Func<decimal[], decimal> Product()
        {
            var left = Unary();
            while (true)
            {
                var l = left;
                if (Take("*")) { var r = Unary(); left = v => l(v) * r(v); }
                else if (Take("/")) { var r = Unary(); left = v => r(v) is var d && d == 0 ? 0 : l(v) / d; }
                else if (Take("%")) { var r = Unary(); left = v => r(v) is var d && d == 0 ? 0 : l(v) % d; }
                else return left;
            }
        }

        Func<decimal[], decimal> Unary()
        {
            if (Take("-")) { var x = Unary(); return v => -x(v); }
            if (Take("!")) { var x = Unary(); return v => x(v) == 0 ? 1 : 0; }
            return Atom();
        }

        Func<decimal[], decimal> Atom()
        {
            Skip();
            if (Take("("))
            {
                var inner = Expression();
                if (!Take(")")) throw Wrong("\")\" expected");
                return inner;
            }
            if (at < text.Length && (char.IsDigit(text[at]) || text[at] == '.'))
            {
                int start = at;
                while (at < text.Length && (char.IsDigit(text[at]) || text[at] == '.')) at++;
                decimal number = decimal.Parse(text[start..at], CultureInfo.InvariantCulture);
                return _ => number;
            }
            if (at < text.Length && (char.IsLetter(text[at]) || text[at] == '_'))
            {
                int start = at;
                while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '.')) at++;
                string name = text[start..at];
                if (Take("(")) return Call(name);
                int index = -1;
                for (int i = 0; i < names.Count; i++) if (names[i] == name) { index = i; break; }
                if (index < 0) throw Wrong($"unknown name \"{name}\" (this quantity has: {string.Join(", ", names)})");
                return v => v[index];
            }
            throw Wrong("a number, a name or \"(\" expected");
        }

        Func<decimal[], decimal> Call(string function)
        {
            var args = new List<Func<decimal[], decimal>>();
            if (!Take(")"))
            {
                do args.Add(Expression()); while (Take(","));
                if (!Take(")")) throw Wrong("\")\" expected");
            }
            Func<decimal[], decimal> Need(int count, Func<decimal[], decimal> made) =>
                args.Count == count ? made : throw Wrong($"{function} takes {count} argument(s)");
            var a = args;
            return function switch
            {
                "floor" => Need(1, v => decimal.Floor(a[0](v))),
                "ceil" => Need(1, v => decimal.Ceiling(a[0](v))),
                "trunc" => Need(1, v => decimal.Truncate(a[0](v))),
                "round" => Need(1, v => decimal.Round(a[0](v), MidpointRounding.AwayFromZero)),
                "abs" => Need(1, v => Math.Abs(a[0](v))),
                "min" when a.Count >= 1 => v => { decimal m = a[0](v); for (int i = 1; i < a.Count; i++) m = Math.Min(m, a[i](v)); return m; },
                "max" when a.Count >= 1 => v => { decimal m = a[0](v); for (int i = 1; i < a.Count; i++) m = Math.Max(m, a[i](v)); return m; },
                "clamp" => Need(3, v => Math.Clamp(a[0](v), a[1](v), Math.Max(a[1](v), a[2](v)))),
                "pow" => Need(2, v => (decimal)Math.Pow((double)a[0](v), (double)a[1](v))),
                _ => throw Wrong($"unknown function \"{function}\""),
            };
        }
    }
}

/// <summary>
/// The quantities whose formula is a table row (fx_quantities.formula), by id. A quantity the code works out hands
/// its inputs over by name and gets the formula's answer back; "code" is always one of the inputs (the value the old
/// code gave), so a formula can fall back to it for a case it does not cover yet. A row whose formula is "code" (the
/// default), or one that does not compile for its inputs, leaves the code's value. <see cref="UseTable"/> turns every
/// formula off (a testing switch). Mods can set their own with <see cref="Set"/>.
/// </summary>
public static class Quantities
{
    /// <summary>Off: every quantity is the code's own value again.</summary>
    public static volatile bool UseTable = true;

    static Dictionary<string, string> _rows = new(StringComparer.Ordinal);
    static readonly Dictionary<string, string> _set = new(StringComparer.Ordinal);
    // The formulas in force (a mod's own over the table's), replaced whole: read without a lock.
    static volatile Dictionary<string, string> _effective = new(StringComparer.Ordinal);
    // Each quantity's compiled formula for the inputs its site hands over (one site per quantity, by the array).
    static volatile Dictionary<string, (IReadOnlyList<string> Names, Formula? Formula)> _compiled = new(StringComparer.Ordinal);
    static readonly object Gate = new();

    static void Publish()
    {
        var effective = new Dictionary<string, string>(_rows, StringComparer.Ordinal);
        foreach (var (id, text) in _set) effective[id] = text;
        _effective = effective;
        _compiled = new(StringComparer.Ordinal);
    }

    /// <summary>The table's formulas. Called when the game data loads.</summary>
    public static void Load(IEnumerable<(string Id, string Formula)> rows)
    {
        var next = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, formula) in rows)
            if (!string.IsNullOrWhiteSpace(formula) && formula.Trim() != "code") next[id] = formula.Trim();
        lock (Gate) { _rows = next; Publish(); }
    }

    /// <summary>A mod's or module's own formula for a quantity, in place of the table's; null takes it back.</summary>
    public static void Set(string id, string? formula)
    {
        lock (Gate) { if (formula is null) _set.Remove(id); else _set[id] = formula; Publish(); }
    }

    /// <summary>Whether the quantity has a formula now (cheap: a site checks it before it gathers its inputs).</summary>
    public static bool Active(string id) => UseTable && _effective.ContainsKey(id);

    /// <summary>The formula text a quantity has now, or null for the code's own.</summary>
    public static string? Text(string id) => _effective.GetValueOrDefault(id);

    /// <summary>The compiled formula for <paramref name="id"/> with the inputs <paramref name="names"/> ("code" is
    /// added first), or null when it has none or it does not compile (that is said once in the log).</summary>
    public static Formula? For(string id, IReadOnlyList<string> names)
    {
        if (!UseTable || !_effective.TryGetValue(id, out var text)) return null;
        var compiled = _compiled;
        if (compiled.TryGetValue(id, out var known) && ReferenceEquals(known.Names, names)) return known.Formula;
        Formula? formula;
        try { formula = Formula.Compile(text, ["code", .. names]); }
        catch (FormatException ex) { Console.WriteLine($"[quantities] {id}: {ex.Message}; the code's own value is used"); formula = null; }
        lock (Gate)
            if (ReferenceEquals(compiled, _compiled))
                _compiled = new(_compiled, StringComparer.Ordinal) { [id] = (names, formula) };
        return formula;
    }

    /// <summary>The quantity: the formula's answer for these inputs, or <paramref name="code"/> when it has none.
    /// <paramref name="values"/> are in the order of <paramref name="names"/>.</summary>
    public static decimal Of(string id, decimal code, IReadOnlyList<string> names, ReadOnlySpan<decimal> values)
    {
        if (For(id, names) is not { } formula) return code;
        var all = new decimal[values.Length + 1];
        all[0] = code;
        values.CopyTo(all.AsSpan(1));
        return formula.Run(all);
    }
}
