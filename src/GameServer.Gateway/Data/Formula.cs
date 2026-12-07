using System.Globalization;
using System.Linq.Expressions;

/// <summary>
/// A formula written in a table row, compiled once and worked out in decimals (the pool code's own arithmetic, so a
/// formula can match it to the last unit). The language: numbers; names (letters, digits, underscores and dots);
/// <c>+ - * / %</c>; <c>&lt; &lt;= &gt; &gt;= == !=</c>; <c>&amp;&amp; || !</c>; <c>a ? b : c</c>; parentheses; and
/// <c>floor ceil trunc round (half away from zero) round_even (half to even) abs min max clamp(x, low, high) pow(x, n)</c>. A comparison or <c>!</c> gives 1 or 0, and any
/// number other than 0 is true. The names a formula may use are the ones its quantity hands over (<see cref="Quantities"/>):
/// a name nobody hands over is refused when the formula is compiled. A leading <c>float32:</c> evaluates each
/// operation in single precision for mechanics whose original arithmetic uses floats.
/// </summary>
public sealed class Formula
{
    readonly Func<decimal[], decimal>? run;
    readonly Func<double[], double>? runDouble;

    public string Text { get; }
    /// <summary>The names the formula reads, in the order <see cref="Run"/> takes their values.</summary>
    public IReadOnlyList<string> Names { get; }

    Formula(string text, IReadOnlyList<string> names, Func<decimal[], decimal>? run, Func<double[], double>? runDouble)
    { Text = text; Names = names; this.run = run; this.runDouble = runDouble; }

    /// <summary>Whether it was compiled for doubles (<see cref="RunDouble"/>) rather than decimals.</summary>
    public bool IsDouble => runDouble is not null;

    /// <summary>Works it out; <paramref name="values"/> in the order of the names the formula was compiled with.</summary>
    public decimal Run(decimal[] values) => run is not null ? run(values) : (decimal)runDouble!([.. values.Select(v => (double)v)]);

    /// <summary>The same in doubles, for a formula compiled with <c>inDoubles</c> (a site whose code works in doubles
    /// and runs on every hit).</summary>
    public double RunDouble(double[] values) => runDouble is not null ? runDouble(values) : (double)run!([.. values.Select(v => (decimal)v)]);

    /// <summary>Compiles <paramref name="text"/> for the inputs <paramref name="names"/> to a delegate (an expression
    /// tree: fast enough for a formula worked out on every hit); throws a FormatException that says what is wrong and
    /// where.</summary>
    public static Formula Compile(string text, IReadOnlyList<string> names, bool inDoubles = false)
    {
        const string singlePrefix = "float32:";
        var valueType = inDoubles ? typeof(double) : typeof(decimal);
        var source = text.TrimStart();
        bool single = source.StartsWith(singlePrefix, StringComparison.Ordinal);
        var input = Expression.Parameter(valueType.MakeArrayType(), "v");
        var parser = new Parser(single ? source[singlePrefix.Length..] : source, names, input,
            single ? typeof(float) : valueType);
        var body = parser.Expression();
        parser.End();
        if (single) body = Expression.Convert(body, valueType);
        return inDoubles
            ? new(text, names, null, System.Linq.Expressions.Expression.Lambda<Func<double[], double>>(body, input).Compile())
            : new(text, names, System.Linq.Expressions.Expression.Lambda<Func<decimal[], decimal>>(body, input).Compile(), null);
    }

    // Helpers the compiled formulas call.
    static float Pow(float x, float n) => MathF.Pow(x, n);
    static float Sqrt(float x) => MathF.Sqrt(x);
    static float Log10(float x) => x <= 0 ? 0 : MathF.Log10(x);
    static float Ln(float x) => x <= 0 ? 0 : MathF.Log(x);
    static float Divide(float a, float b) => b == 0 ? 0 : a / b;
    static float Remainder(float a, float b) => b == 0 ? 0 : a % b;
    static float Clamp(float x, float low, float high) => Math.Clamp(x, low, Math.Max(low, high));
    static float RoundAway(float x) => MathF.Round(x, MidpointRounding.AwayFromZero);
    static float RoundEven(float x) => MathF.Round(x, MidpointRounding.ToEven);
    static float Floor(float x) => MathF.Floor(x);
    static float Ceiling(float x) => MathF.Ceiling(x);
    static float Truncate(float x) => MathF.Truncate(x);
    static decimal Pow(decimal x, decimal n) => (decimal)Math.Pow((double)x, (double)n);
    static decimal Sqrt(decimal x) => (decimal)Math.Sqrt((double)x);
    static decimal Log10(decimal x) => x <= 0m ? 0m : (decimal)Math.Log10((double)x);
    static decimal Ln(decimal x) => x <= 0m ? 0m : (decimal)Math.Log((double)x);
    static decimal Divide(decimal a, decimal b) => b == 0 ? 0 : a / b;
    static decimal Remainder(decimal a, decimal b) => b == 0 ? 0 : a % b;
    static decimal Clamp(decimal x, decimal low, decimal high) => Math.Clamp(x, low, Math.Max(low, high));
    static decimal RoundAway(decimal x) => decimal.Round(x, MidpointRounding.AwayFromZero);
    static double Pow(double x, double n) => Math.Pow(x, n);
    static double Sqrt(double x) => Math.Sqrt(x);
    static double Log10(double x) => x <= 0d ? 0d : Math.Log10(x);
    static double Ln(double x) => x <= 0d ? 0d : Math.Log(x);
    static double Divide(double a, double b) => b == 0 ? 0 : a / b;
    static double Remainder(double a, double b) => b == 0 ? 0 : a % b;
    static double Clamp(double x, double low, double high) => Math.Clamp(x, low, Math.Max(low, high));
    static double RoundAway(double x) => Math.Round(x, MidpointRounding.AwayFromZero);
    static decimal RoundEven(decimal x) => decimal.Round(x, MidpointRounding.ToEven);
    static double RoundEven(double x) => Math.Round(x, MidpointRounding.ToEven);
    static decimal Floor(decimal x) => decimal.Floor(x);
    static double Floor(double x) => Math.Floor(x);
    static decimal Ceiling(decimal x) => decimal.Ceiling(x);
    static double Ceiling(double x) => Math.Ceiling(x);
    static decimal Truncate(decimal x) => decimal.Truncate(x);
    static double Truncate(double x) => Math.Truncate(x);

    sealed class Parser(string text, IReadOnlyList<string> names, System.Linq.Expressions.ParameterExpression input, Type num)
    {
        int at;
        System.Linq.Expressions.ConstantExpression Constant(decimal value) =>
            System.Linq.Expressions.Expression.Constant(Convert.ChangeType(value, num, CultureInfo.InvariantCulture), num);
        System.Linq.Expressions.ConstantExpression Zero => Constant(0m);
        System.Linq.Expressions.ConstantExpression One => Constant(1m);

        void Skip() { while (at < text.Length && char.IsWhiteSpace(text[at])) at++; }

        bool Take(string token)
        {
            Skip();
            if (string.CompareOrdinal(text, at, token, 0, token.Length) != 0) return false;
            // "<" must not take the first sign of "<=", nor "!" of "!=" ...
            if (token.Length == 1 && at + 1 < text.Length && "<>!".Contains(token[0]) && text[at + 1] == '=') return false;
            at += token.Length;
            return true;
        }

        FormatException Wrong(string what) => new($"formula \"{text}\": {what} at {at + 1}");

        public void End() { Skip(); if (at != text.Length) throw Wrong("unexpected text"); }

        System.Linq.Expressions.Expression Truth(System.Linq.Expressions.Expression x) => System.Linq.Expressions.Expression.NotEqual(x, Zero);
        System.Linq.Expressions.Expression Number(System.Linq.Expressions.Expression test) => System.Linq.Expressions.Expression.Condition(test, One, Zero);
        System.Linq.Expressions.Expression Call(string method, params System.Linq.Expressions.Expression[] args) =>
            System.Linq.Expressions.Expression.Call(typeof(Formula).GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static,
                [.. args.Select(_ => num)])!, args);
        System.Linq.Expressions.Expression Library(Type type, string method, params System.Linq.Expressions.Expression[] args) =>
            System.Linq.Expressions.Expression.Call(type.GetMethod(method, [.. args.Select(_ => num)])!, args);

        public System.Linq.Expressions.Expression Expression()
        {
            var condition = Or();
            if (!Take("?")) return condition;
            var yes = Expression();
            if (!Take(":")) throw Wrong("\":\" expected");
            var no = Expression();
            return System.Linq.Expressions.Expression.Condition(Truth(condition), yes, no);
        }

        System.Linq.Expressions.Expression Or()
        {
            var left = And();
            while (Take("||")) left = Number(System.Linq.Expressions.Expression.OrElse(Truth(left), Truth(And())));
            return left;
        }

        System.Linq.Expressions.Expression And()
        {
            var left = Compare();
            while (Take("&&")) left = Number(System.Linq.Expressions.Expression.AndAlso(Truth(left), Truth(Compare())));
            return left;
        }

        System.Linq.Expressions.Expression Compare()
        {
            var left = Sum();
            while (true)
            {
                if (Take("<=")) left = Number(System.Linq.Expressions.Expression.LessThanOrEqual(left, Sum()));
                else if (Take(">=")) left = Number(System.Linq.Expressions.Expression.GreaterThanOrEqual(left, Sum()));
                else if (Take("==")) left = Number(System.Linq.Expressions.Expression.Equal(left, Sum()));
                else if (Take("!=")) left = Number(System.Linq.Expressions.Expression.NotEqual(left, Sum()));
                else if (Take("<")) left = Number(System.Linq.Expressions.Expression.LessThan(left, Sum()));
                else if (Take(">")) left = Number(System.Linq.Expressions.Expression.GreaterThan(left, Sum()));
                else return left;
            }
        }

        System.Linq.Expressions.Expression Sum()
        {
            var left = Product();
            while (true)
            {
                if (Take("+")) left = System.Linq.Expressions.Expression.Add(left, Product());
                else if (Take("-")) left = System.Linq.Expressions.Expression.Subtract(left, Product());
                else return left;
            }
        }

        System.Linq.Expressions.Expression Product()
        {
            var left = Unary();
            while (true)
            {
                if (Take("*")) left = System.Linq.Expressions.Expression.Multiply(left, Unary());
                else if (Take("/")) left = Call(nameof(Divide), left, Unary());
                else if (Take("%")) left = Call(nameof(Remainder), left, Unary());
                else return left;
            }
        }

        System.Linq.Expressions.Expression Unary()
        {
            if (Take("-")) return System.Linq.Expressions.Expression.Negate(Unary());
            if (Take("!")) return Number(System.Linq.Expressions.Expression.Equal(Unary(), Zero));
            return Atom();
        }

        System.Linq.Expressions.Expression Atom()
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
                return Constant(decimal.Parse(text[start..at], CultureInfo.InvariantCulture));
            }
            if (at < text.Length && (char.IsLetter(text[at]) || text[at] == '_'))
            {
                int start = at;
                while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '.')) at++;
                string name = text[start..at];
                if (Take("(")) return Function(name);
                int index = -1;
                for (int i = 0; i < names.Count; i++) if (names[i] == name) { index = i; break; }
                if (index < 0) throw Wrong($"unknown name \"{name}\" (this quantity has: {string.Join(", ", names)})");
                var value = System.Linq.Expressions.Expression.ArrayIndex(input, System.Linq.Expressions.Expression.Constant(index));
                return value.Type == num ? value : System.Linq.Expressions.Expression.Convert(value, num);
            }
            throw Wrong("a number, a name or \"(\" expected");
        }

        System.Linq.Expressions.Expression Function(string function)
        {
            var a = new List<System.Linq.Expressions.Expression>();
            if (!Take(")"))
            {
                do a.Add(Expression()); while (Take(","));
                if (!Take(")")) throw Wrong("\")\" expected");
            }
            System.Linq.Expressions.Expression Need(int count, Func<System.Linq.Expressions.Expression> made) =>
                a.Count == count ? made() : throw Wrong($"{function} takes {count} argument(s)");
            System.Linq.Expressions.Expression Fold(string method)
            {
                if (a.Count == 0) throw Wrong($"{function} takes at least one argument");
                var folded = a[0];
                for (int i = 1; i < a.Count; i++) folded = Library(typeof(Math), method, folded, a[i]);
                return folded;
            }
            return function switch
            {
                "floor" => Need(1, () => Call(nameof(Floor), a[0])),
                "ceil" => Need(1, () => Call(nameof(Ceiling), a[0])),
                "trunc" => Need(1, () => Call(nameof(Truncate), a[0])),
                "round" => Need(1, () => Call(nameof(RoundAway), a[0])),
                "round_even" => Need(1, () => Call(nameof(RoundEven), a[0])),
                "abs" => Need(1, () => Library(typeof(Math), "Abs", a[0])),
                "min" => Fold("Min"),
                "max" => Fold("Max"),
                "clamp" => Need(3, () => Call(nameof(Clamp), a[0], a[1], a[2])),
                "pow" => Need(2, () => Call(nameof(Pow), a[0], a[1])),
                "sqrt" => Need(1, () => Call(nameof(Sqrt), a[0])),
                "log10" => Need(1, () => Call(nameof(Log10), a[0])),
                "ln" => Need(1, () => Call(nameof(Ln), a[0])),
                _ => throw Wrong($"unknown function \"{function}\""),
            };
        }
    }
}

/// <summary>
/// The quantities whose formula is a table row (fx_quantities.formula), by id. A quantity the code works out hands
/// its inputs over by name and gets the formula's answer back; "code" is always one of the inputs (the value the old
/// code gave), so a formula can fall back to it for a case it does not cover yet. A row whose formula is "code" (the
/// default), or one that does not compile for its inputs, leaves the code's value. Mods can set their own with <see cref="Set"/>
/// or <see cref="SetScoped"/>.
/// </summary>
public static class Quantities
{
    static Dictionary<string, string> _rows = new(StringComparer.Ordinal);
    static readonly Dictionary<string, string> _set = new(StringComparer.Ordinal);
    // The formulas in force (a mod's own over the table's), replaced whole: read without a lock.
    static volatile Dictionary<string, string> _effective = new(StringComparer.Ordinal);
    // Each quantity's compiled formula for the inputs its site hands over (one site per quantity, by the array).
    static volatile Dictionary<string, (IReadOnlyList<string> Names, Formula? Formula)> _compiled = new(StringComparer.Ordinal);
    static readonly object Gate = new();
    [ThreadStatic] static decimal[][]? _buffers;
    [ThreadStatic] static double[][]? _doubleBuffers;

    /// <summary>Raised after the formulas in force change (a load, a mod's own): for sites that cache a hook.</summary>
    public static event Action? Changed;

    static void Publish()
    {
        var effective = new Dictionary<string, string>(_rows, StringComparer.Ordinal);
        foreach (var layer in _scopedSets)
            foreach (var (id, text) in layer) effective[id] = text;
        foreach (var (id, text) in _set) effective[id] = text;
        _effective = effective;
        _compiled = new(StringComparer.Ordinal);
        Interlocked.Increment(ref _version);
        Changed?.Invoke();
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

    static readonly List<IReadOnlyDictionary<string, string>> _scopedSets = [];

    /// <summary>Applies a mod's batch of formula overrides on top of the table; disposing removes them and republishes.</summary>
    public static IDisposable SetScoped(IReadOnlyDictionary<string, string> overrides)
    {
        if (overrides.Count == 0) return EmptyScoped.Instance;
        lock (Gate) { _scopedSets.Add(overrides); Publish(); }
        return new ScopedHandle(overrides);
    }

    /// <summary>Applies a mod's batch of formula overrides bound to <paramref name="owner"/> via <see cref="GameEventOwners.Own"/>.</summary>
    public static IDisposable SetScoped(string owner, IReadOnlyDictionary<string, string> overrides)
    {
        var handle = SetScoped(overrides);
        if (!string.IsNullOrWhiteSpace(owner)) GameEventOwners.Own(owner, handle);
        return handle;
    }

    sealed class EmptyScoped : IDisposable { public static readonly EmptyScoped Instance = new(); public void Dispose() { } }

    sealed class ScopedHandle(IReadOnlyDictionary<string, string> overrides) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Gate) { if (_scopedSets.Remove(overrides)) Publish(); }
        }
    }

    /// <summary>Goes up each time the formulas in force change: a site that caches a number from a formula keeps it
    /// while this stays the same.</summary>
    public static int Version => Volatile.Read(ref _version);
    static int _version;

    static readonly string[] NoInputs = [];

    /// <summary>A number with no inputs ("4" seconds, "90" %): the formula's, or <paramref name="code"/>.</summary>
    public static double Constant(string id, double code) =>
        For(id, NoInputs, inDoubles: true) is { } formula ? RunDouble(formula, code, []) : code;

    /// <summary>Whether the quantity has a formula now (cheap: a site checks it before it gathers its inputs).</summary>
    public static bool Active(string id) => _effective.ContainsKey(id);

    /// <summary>The formula text a quantity has now, or null for the code's own.</summary>
    public static string? Text(string id) => _effective.GetValueOrDefault(id);

    /// <summary>The compiled formula for <paramref name="id"/> with the inputs <paramref name="names"/> ("code" is
    /// added first), or null when it has none or it does not compile (that is said once in the log).</summary>
    public static Formula? For(string id, IReadOnlyList<string> names, bool inDoubles = false)
    {
        if (!_effective.TryGetValue(id, out var text)) return null;
        var compiled = _compiled;
        if (compiled.TryGetValue(id, out var known) && ReferenceEquals(known.Names, names) && known.Formula?.IsDouble != !inDoubles) return known.Formula;
        Formula? formula;
        try { formula = Formula.Compile(text, ["code", .. names], inDoubles); }
        catch (FormatException ex) { Console.WriteLine($"[quantities] {id}: {ex.Message}; the code's own value is used"); formula = null; }
        lock (Gate)
            if (ReferenceEquals(compiled, _compiled))
                _compiled = new(_compiled, StringComparer.Ordinal) { [id] = (names, formula) };
        return formula;
    }

    /// <summary>The same for a formula compiled in doubles: no buffer of decimals.</summary>
    public static double RunDouble(Formula formula, double code, ReadOnlySpan<double> values)
    {
        var buffers = _doubleBuffers ??= new double[32][];
        int size = values.Length + 1;
        var all = size < buffers.Length ? buffers[size] ??= new double[size] : new double[size];
        all[0] = code;
        values.CopyTo(all.AsSpan(1));
        return formula.RunDouble(all);
    }

    /// <summary>Works out a formula already in hand (a hook that keeps the compiled formula): "code" first, then
    /// <paramref name="values"/>.</summary>
    public static decimal Run(Formula formula, decimal code, ReadOnlySpan<decimal> values)
    {
        var buffers = _buffers ??= new decimal[32][];
        int size = values.Length + 1;
        var all = size < buffers.Length ? buffers[size] ??= new decimal[size] : new decimal[size];
        all[0] = code;
        values.CopyTo(all.AsSpan(1));
        return formula.Run(all);
    }

    /// <summary>The quantity: the formula's answer for these inputs, or <paramref name="code"/> when it has none.
    /// <paramref name="values"/> are in the order of <paramref name="names"/>.</summary>
    public static decimal Of(string id, decimal code, IReadOnlyList<string> names, ReadOnlySpan<decimal> values)
    {
        if (For(id, names) is not { } formula) return code;
        // One buffer per thread and size: a formula is worked out on every hit for some quantities.
        var buffers = _buffers ??= new decimal[32][];
        int size = values.Length + 1;
        var all = size < buffers.Length ? buffers[size] ??= new decimal[size] : new decimal[size];
        all[0] = code;
        values.CopyTo(all.AsSpan(1));
        return formula.Run(all);
    }
}
