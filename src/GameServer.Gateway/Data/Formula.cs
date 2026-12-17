using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

/// <summary>
/// A formula written in an <c>fx_quantities</c> row, compiled once to a delegate and evaluated in decimals or doubles.
/// Numbers; names (letters, digits, underscores and dots); <c>+ - * / %</c>; <c>&lt; &lt;= &gt; &gt;= == !=</c>;
/// <c>&amp;&amp; || !</c>; <c>a ? b : c</c>; parentheses; and
/// <c>floor ceil trunc round round_even abs min max clamp pow sqrt cbrt log10 ln float32 safe_div</c>.
/// </summary>
public sealed class Formula
{
    const int MaxParseDepth = 64;
    const int MaxTextLength = 4096;
    const int MaxNodes = 512;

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
    public decimal Run(decimal[] values) =>
        run is not null ? run(values) : SafeFromDouble(runDouble!([.. values.Select(v => (double)v)]));

    /// <summary>The same in doubles, for a formula compiled with <c>inDoubles</c>.</summary>
    public double RunDouble(double[] values) =>
        runDouble is not null ? runDouble(values) : (double)run!([.. values.Select(SafeFromDouble)]);

    /// <summary>Compiles <paramref name="text"/> for <paramref name="names"/> to an expression-tree delegate;
    /// throws <see cref="FormatException"/> on invalid syntax, unknown names/functions, literal overflow, or excessive length/nesting/complexity.</summary>
    public static Formula Compile(string text, IReadOnlyList<string> names, bool inDoubles = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(names);
        if (text.Length > MaxTextLength)
            throw new FormatException($"formula exceeds maximum length ({MaxTextLength})");
        var num = inDoubles ? typeof(double) : typeof(decimal);
        var input = Expression.Parameter(num.MakeArrayType(), "v");
        var parser = new Parser(text, names, input, num, allowAnyName: false);
        var body = parser.ParseExpression();
        parser.End();
        return inDoubles
            ? new(text, names, null, Expression.Lambda<Func<double[], double>>(body, input).Compile())
            : new(text, names, Expression.Lambda<Func<decimal[], decimal>>(body, input).Compile(), null);
    }

    /// <summary>Validates formula syntax, length, nesting, node count, literals, and function signatures without compiling.</summary>
    public static void ValidateSyntax(string text, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            if (text.Length > MaxTextLength)
                throw new FormatException($"formula exceeds maximum length ({MaxTextLength})");
            var input = Expression.Parameter(typeof(decimal[]), "v");
            var parser = new Parser(text, [], input, typeof(decimal), allowAnyName: true);
            _ = parser.ParseExpression();
            parser.End();
        }
        catch (FormatException ex) when (id is not null)
        {
            throw new FormatException($"fx_quantities.{id}: {ex.Message}", ex);
        }
    }

    static decimal SafeFromDouble(double value) =>
        double.IsNaN(value) ? 0m
        : value >= (double)decimal.MaxValue ? decimal.MaxValue
        : value <= (double)decimal.MinValue ? decimal.MinValue
        : (decimal)value;

    // Helpers called by compiled expression trees.
    static decimal Pow(decimal x, decimal n) => SafeFromDouble(Math.Pow((double)x, (double)n));
    static decimal Sqrt(decimal x) => x <= 0m ? 0m : SafeFromDouble(Math.Sqrt((double)x));
    static decimal Cbrt(decimal x) => SafeFromDouble(Math.Cbrt((double)x));
    static decimal Log10(decimal x) => x <= 0m ? 0m : SafeFromDouble(Math.Log10((double)x));
    static decimal Ln(decimal x) => x <= 0m ? 0m : SafeFromDouble(Math.Log((double)x));
    static decimal Divide(decimal a, decimal b) => b == 0m ? 0m : a / b;
    static decimal Remainder(decimal a, decimal b) => b == 0m ? 0m : a % b;
    static decimal Clamp(decimal x, decimal low, decimal high) => Math.Clamp(x, low, Math.Max(low, high));
    static decimal RoundAway(decimal x) => decimal.Round(x, MidpointRounding.AwayFromZero);
    static decimal RoundEven(decimal x) => decimal.Round(x, MidpointRounding.ToEven);
    static decimal Floor(decimal x) => decimal.Floor(x);
    static decimal Ceiling(decimal x) => decimal.Ceiling(x);
    static decimal Truncate(decimal x) => decimal.Truncate(x);
    static decimal Float32(decimal x) => SafeFromDouble((double)(float)x);

    static double Pow(double x, double n) => Math.Pow(x, n);
    static double Sqrt(double x) => x <= 0d ? 0d : Math.Sqrt(x);
    static double Cbrt(double x) => Math.Cbrt(x);
    static double Log10(double x) => x <= 0d ? 0d : Math.Log10(x);
    static double Ln(double x) => x <= 0d ? 0d : Math.Log(x);
    static double Divide(double a, double b) => b == 0d ? 0d : a / b;
    static double Clamp(double x, double low, double high) =>
        double.IsNaN(x) ? low : Math.Clamp(x, low, Math.Max(low, high));
    static double RoundAway(double x) => double.IsFinite(x) ? Math.Round(x, MidpointRounding.AwayFromZero) : x;
    static double RoundEven(double x) => double.IsFinite(x) ? Math.Round(x, MidpointRounding.ToEven) : x;
    static double Floor(double x) => Math.Floor(x);
    static double Ceiling(double x) => Math.Ceiling(x);
    static double Truncate(double x) => Math.Truncate(x);
    static double Float32(double x) => (double)(float)x;

    sealed class Parser(string text, IReadOnlyList<string> names, ParameterExpression input, Type num, bool allowAnyName)
    {
        int at;
        int depth;
        int nodes;

        Expression Node(Expression expr)
        {
            if (++nodes > MaxNodes) throw Wrong($"formula exceeds maximum complexity ({MaxNodes} nodes)");
            return expr;
        }

        Expression Zero => Constant(0);
        Expression One => Constant(1);

        Expression Constant(decimal value) =>
            Node(Expression.Constant(num == typeof(double) ? (double)value : value, num));

        void Skip()
        {
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
        }

        bool Take(string token)
        {
            Skip();
            if (at + token.Length > text.Length || string.CompareOrdinal(text, at, token, 0, token.Length) != 0)
                return false;
            if (token.Length == 1 && at + 1 < text.Length && "<>!".Contains(token[0]) && text[at + 1] == '=')
                return false;
            at += token.Length;
            return true;
        }

        FormatException Wrong(string what) => new($"formula \"{text}\": {what} at {at + 1}");

        void Enter()
        {
            if (++depth > MaxParseDepth) throw Wrong("formula nesting exceeds maximum depth");
        }

        public void End()
        {
            Skip();
            if (at != text.Length) throw Wrong("unexpected text");
        }

        Expression Truth(Expression x) => Expression.NotEqual(x, Zero);
        Expression Number(Expression test) => Node(Expression.Condition(test, One, Zero));

        Expression Call(string method, params Expression[] args) =>
            Node(Expression.Call(typeof(Formula).GetMethod(method,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static,
                [.. args.Select(_ => num)])!, args));

        Expression Library(Type type, string method, params Expression[] args) =>
            Node(Expression.Call(type.GetMethod(method, [.. args.Select(_ => num)])!, args));

        public Expression ParseExpression()
        {
            Enter();
            try
            {
                var condition = Or();
                if (!Take("?")) return condition;
                var yes = ParseExpression();
                if (!Take(":")) throw Wrong("\":\" expected");
                var no = ParseExpression();
                return Node(Expression.Condition(Truth(condition), yes, no));
            }
            finally { depth--; }
        }

        Expression Or()
        {
            var left = And();
            while (Take("||")) left = Number(Expression.OrElse(Truth(left), Truth(And())));
            return left;
        }

        Expression And()
        {
            var left = Compare();
            while (Take("&&")) left = Number(Expression.AndAlso(Truth(left), Truth(Compare())));
            return left;
        }

        Expression Compare()
        {
            var left = Sum();
            while (true)
            {
                if (Take("<=")) left = Number(Expression.LessThanOrEqual(left, Sum()));
                else if (Take(">=")) left = Number(Expression.GreaterThanOrEqual(left, Sum()));
                else if (Take("==")) left = Number(Expression.Equal(left, Sum()));
                else if (Take("!=")) left = Number(Expression.NotEqual(left, Sum()));
                else if (Take("<")) left = Number(Expression.LessThan(left, Sum()));
                else if (Take(">")) left = Number(Expression.GreaterThan(left, Sum()));
                else return left;
            }
        }

        Expression Sum()
        {
            var left = Product();
            while (true)
            {
                if (Take("+")) left = Node(Expression.Add(left, Product()));
                else if (Take("-")) left = Node(Expression.Subtract(left, Product()));
                else return left;
            }
        }

        Expression Product()
        {
            var left = Unary();
            while (true)
            {
                if (Take("*")) left = Node(Expression.Multiply(left, Unary()));
                else if (Take("/"))
                    left = num == typeof(double)
                        ? Node(Expression.Divide(left, Unary()))
                        : Call(nameof(Divide), left, Unary());
                else if (Take("%"))
                    left = num == typeof(double)
                        ? Node(Expression.Modulo(left, Unary()))
                        : Call(nameof(Remainder), left, Unary());
                else return left;
            }
        }

        Expression Unary()
        {
            Enter();
            try
            {
                if (Take("-")) return Node(Expression.Negate(Unary()));
                if (Take("!")) return Number(Expression.Equal(Unary(), Zero));
                return Atom();
            }
            finally { depth--; }
        }

        Expression Atom()
        {
            Skip();
            if (Take("("))
            {
                var inner = ParseExpression();
                if (!Take(")")) throw Wrong("\")\" expected");
                return inner;
            }
            if (at < text.Length && (char.IsDigit(text[at]) || text[at] == '.'))
            {
                int start = at;
                while (at < text.Length && (char.IsDigit(text[at]) || text[at] == '.')) at++;
                string token = text[start..at];
                decimal parsed;
                try { parsed = decimal.Parse(token, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture); }
                catch (Exception ex) when (ex is FormatException or OverflowException)
                {
                    throw Wrong(ex is OverflowException ? "number is out of range" : $"invalid number \"{token}\"");
                }
                return Constant(parsed);
            }
            if (at < text.Length && (char.IsLetter(text[at]) || text[at] == '_'))
            {
                int start = at;
                while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] is '_' or '.')) at++;
                string name = text[start..at];
                if (Take("(")) return Function(name);
                if (allowAnyName) return Zero;
                int index = -1;
                for (int i = 0; i < names.Count; i++) if (names[i] == name) { index = i; break; }
                if (index < 0) throw Wrong($"unknown name \"{name}\" (this quantity has: {string.Join(", ", names)})");
                return Node(Expression.ArrayIndex(input, Expression.Constant(index)));
            }
            throw Wrong("a number, a name or \"(\" expected");
        }

        Expression Function(string function)
        {
            Enter();
            try
            {
                var a = new List<Expression>();
                if (!Take(")"))
                {
                    do a.Add(ParseExpression()); while (Take(","));
                    if (!Take(")")) throw Wrong("\")\" expected");
                }
                Expression Need(int count, Func<Expression> made) =>
                    a.Count == count ? made() : throw Wrong($"{function} takes {count} argument(s)");
                Expression Fold(string method)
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
                    "cbrt" => Need(1, () => Call(nameof(Cbrt), a[0])),
                    "log10" => Need(1, () => Call(nameof(Log10), a[0])),
                    "ln" => Need(1, () => Call(nameof(Ln), a[0])),
                    "float32" => Need(1, () => Call(nameof(Float32), a[0])),
                    "safe_div" => Need(2, () => Call(nameof(Divide), a[0], a[1])),
                    _ => throw Wrong($"unknown function \"{function}\""),
                };
            }
            finally { depth--; }
        }
    }
}

/// <summary>
/// Opt-in formula overrides from <c>fx_quantities</c> and league-scoped mod overlays.
/// When every quantity stays on its default <c>'code'</c> path and no overlay is active, <see cref="HasOverrides"/>
/// is false and call sites execute their retail C# path directly without formula dispatch overhead.
/// </summary>
public static class Quantities
{
    sealed record ScopedEntry(string? Owner, IReadOnlyDictionary<string, string> Overrides);

    sealed class CompiledTable(Dictionary<string, string> effective)
    {
        public static readonly CompiledTable Empty = new(new Dictionary<string, string>(StringComparer.Ordinal));
        public readonly Dictionary<string, string> Effective = effective;
        public readonly ConcurrentDictionary<(string Id, bool InDoubles), (IReadOnlyList<string> Names, Formula? Formula)> Cache = new();
    }

    sealed record LeagueCache(long Revision, CompiledTable Table);

    static Dictionary<string, string> _rows = new(StringComparer.Ordinal);
    static readonly Dictionary<string, string> _set = new(StringComparer.Ordinal);
    static readonly List<ScopedEntry> _scoped = [];
    static CompiledTable _baseTable = CompiledTable.Empty;

    static Quantities() => GameServer.Core.World.CoreQuantities.Bind(
        (id, code, names, values) => Of(id, code, names, values),
        (id, code, names, values) => OfDouble(id, code, names, values));
    static LeagueCache? _globalCache;
    static readonly ConditionalWeakTable<LeagueRuntime, LeagueCache> _leagueTables = new();
    static int _hasScoped;
    static int _hasAny;
    static int _version;
    static long _revision;
    static readonly object Gate = new();

    [ThreadStatic] static decimal[][]? _buffers;
    [ThreadStatic] static double[][]? _doubleBuffers;

    /// <summary>Raised outside the internal lock whenever active formulas change; automatically detaches on module/mod unload.</summary>
    public static readonly GameEvent<Action> Changed = new();

    static void NotifyChanged()
    {
        var subscribers = Changed.Snapshot;
        for (int i = 0; i < subscribers.Length; i++)
        {
            var subscriber = subscribers[i];
            GameEventOwners.Guard(subscriber.Owner, nameof(Quantities) + "." + nameof(Changed), subscriber.Run);
        }
    }

    /// <summary>True when at least one <c>fx_quantities</c> row uses <c>'table'</c> or a scoped override is registered.</summary>
    public static bool HasOverrides => Volatile.Read(ref _hasAny) != 0;

    /// <summary>Monotonic counter incremented whenever active formulas change.</summary>
    public static int Version => Volatile.Read(ref _version);

    static void PublishLocked()
    {
        var effective = new Dictionary<string, string>(_rows, StringComparer.Ordinal);
        foreach (var (k, v) in _set)
        {
            if (string.IsNullOrWhiteSpace(v) || v == "code") effective.Remove(k);
            else effective[k] = v;
        }
        Volatile.Write(ref _baseTable, effective.Count == 0 ? CompiledTable.Empty : new CompiledTable(effective));
        Volatile.Write(ref _globalCache, null);
        Interlocked.Increment(ref _revision);
        Interlocked.Increment(ref _version);
        SourceRevisionClock.Bump();
        Volatile.Write(ref _hasScoped, _scoped.Count > 0 ? 1 : 0);
        bool any = effective.Count > 0 || _scoped.Count > 0;
        Volatile.Write(ref _hasAny, any ? 1 : 0);
        GameServer.Core.World.CoreQuantities.SetHasOverrides(any);
    }

    /// <summary>Validates all active <c>'table'</c> expressions before publishing a reload snapshot.</summary>
    public static void Validate(IReadOnlyDictionary<string, string> rows)
    {
        foreach (var (id, expression) in rows)
            if (!string.IsNullOrWhiteSpace(expression) && expression != "code")
                Formula.ValidateSyntax(expression, id);
    }

    /// <summary>Loads active <c>fx_quantities</c> rows from <c>world.db</c>.</summary>
    public static void Load(IReadOnlyDictionary<string, string> rows)
    {
        lock (Gate)
        {
            _rows = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in rows)
                if (!string.IsNullOrWhiteSpace(v) && v != "code") _rows[k] = v;
            PublishLocked();
        }
        NotifyChanged();
    }

    /// <summary>Clears all loaded table rows, global sets, and scoped overlays.</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _rows = new Dictionary<string, string>(StringComparer.Ordinal);
            _set.Clear();
            _scoped.Clear();
            PublishLocked();
        }
        NotifyChanged();
    }

    /// <summary>Sets or clears a process-wide quantity formula override (null or <c>"code"</c> restores the default).</summary>
    public static void Set(string id, string? expression)
    {
        lock (Gate)
        {
            if (string.IsNullOrWhiteSpace(expression) || expression == "code") _set.Remove(id);
            else _set[id] = expression;
            PublishLocked();
        }
        NotifyChanged();
    }

    /// <summary>Registers global formula overrides until the returned handle is disposed.</summary>
    public static IDisposable SetScoped(IReadOnlyDictionary<string, string> overrides) => SetScoped("", overrides);

    /// <summary>Registers league-scoped formula overrides owned by <paramref name="owner"/>; automatically released on unload.</summary>
    public static IDisposable SetScoped(string owner, IReadOnlyDictionary<string, string> overrides) =>
        SetScoped(owner, overrides, ownHandle: true);

    /// <summary>Registers league-scoped formula overrides owned by <paramref name="owner"/>; binds automatic unload cleanup only when <paramref name="ownHandle"/> is true.</summary>
    public static IDisposable SetScoped(string owner, IReadOnlyDictionary<string, string> overrides, bool ownHandle)
    {
        if (overrides.Count == 0) return EmptyScoped.Instance;
        var entry = new ScopedEntry(string.IsNullOrWhiteSpace(owner) ? null : owner,
            new Dictionary<string, string>(overrides, StringComparer.Ordinal));
        lock (Gate)
        {
            _scoped.Add(entry);
            PublishLocked();
        }
        var handle = new ScopedHandle(entry);
        if (ownHandle && !string.IsNullOrWhiteSpace(owner)) GameEventOwners.Own(owner, handle);
        NotifyChanged();
        return handle;
    }

    sealed class EmptyScoped : IDisposable
    {
        public static readonly EmptyScoped Instance = new();
        public void Dispose() { }
    }

    sealed class ScopedHandle(ScopedEntry entry) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            bool removed;
            lock (Gate)
            {
                removed = _scoped.Remove(entry);
                if (removed) PublishLocked();
            }
            if (removed) NotifyChanged();
        }
    }

    static CompiledTable ActiveTable(LeagueRuntime? league)
    {
        if (Volatile.Read(ref _hasScoped) == 0) return Volatile.Read(ref _baseTable);
        league ??= GameEvents.CurrentLeague();
        long rev = Interlocked.Read(ref _revision);
        if (league is null)
        {
            var global = Volatile.Read(ref _globalCache);
            if (global is not null && global.Revision == rev) return global.Table;
        }
        else if (_leagueTables.TryGetValue(league, out var cached) && cached.Revision == rev)
        {
            return cached.Table;
        }
        lock (Gate)
        {
            rev = Interlocked.Read(ref _revision);
            if (_scoped.Count == 0) return _baseTable;
            if (league is null)
            {
                var global = _globalCache;
                if (global is not null && global.Revision == rev) return global.Table;
            }
            else if (_leagueTables.TryGetValue(league, out var cached) && cached.Revision == rev)
            {
                return cached.Table;
            }
            var merged = new Dictionary<string, string>(_baseTable.Effective, StringComparer.Ordinal);
            foreach (var entry in _scoped)
            {
                if (!string.IsNullOrEmpty(entry.Owner)
                    && (league is not null
                        ? !GameData.AppliesToOwner(entry.Owner, league)
                        : GameEventOwners.RankOf(entry.Owner) is GameEventOwners.LeagueRank or GameEventOwners.LeagueModRank))
                    continue;
                foreach (var (k, v) in entry.Overrides)
                    if (string.IsNullOrWhiteSpace(v) || v == "code") merged.Remove(k);
                    else merged[k] = v;
            }
            var built = new CompiledTable(merged);
            if (league is null) Volatile.Write(ref _globalCache, new(rev, built));
            else _leagueTables.AddOrUpdate(league, new(rev, built));
            return built;
        }
    }

    static readonly string[] NoInputs = [];

    /// <summary>Whether <paramref name="id"/> currently resolves to a table or overlay formula in the active league.</summary>
    public static bool Active(string id, LeagueRuntime? league = null) =>
        Volatile.Read(ref _hasAny) != 0 && ActiveTable(league).Effective.ContainsKey(id);

    /// <summary>The active formula expression for <paramref name="id"/>, or null when using retail <c>'code'</c>.</summary>
    public static string? Text(string id, LeagueRuntime? league = null) =>
        Volatile.Read(ref _hasAny) == 0 ? null : ActiveTable(league).Effective.GetValueOrDefault(id);

    /// <summary>Compiles and caches <paramref name="id"/> for <paramref name="names"/>, or returns null when inactive or invalid.</summary>
    public static Formula? For(string id, IReadOnlyList<string> names, bool inDoubles = false, LeagueRuntime? league = null)
    {
        if (Volatile.Read(ref _hasAny) == 0) return null;
        var table = ActiveTable(league);
        if (!table.Effective.TryGetValue(id, out string? text)) return null;
        var key = (id, inDoubles);
        if (table.Cache.TryGetValue(key, out var cached) && ReferenceEquals(cached.Names, names))
            return cached.Formula;
        Formula? formula;
        try { formula = Formula.Compile(text, ["code", .. names], inDoubles); }
        catch (FormatException ex)
        {
            Console.WriteLine($"[quantities] {id}: {ex.Message}; the code's own value is used");
            formula = null;
        }
        table.Cache[key] = (names, formula);
        return formula;
    }

    /// <summary>Evaluates a zero-input numeric constant in doubles.</summary>
    public static double Constant(string id, double code, LeagueRuntime? league = null)
    {
        if (For(id, NoInputs, inDoubles: true, league) is not { } formula) return code;
        double result = RunDouble(formula, code, []);
        return double.IsFinite(result) ? result : code;
    }

    /// <summary>Evaluates an already compiled double formula without allocating input arrays.</summary>
    public static double RunDouble(Formula formula, double code, ReadOnlySpan<double> values)
    {
        var buffers = _doubleBuffers ??= new double[32][];
        int size = values.Length + 1;
        var all = size < buffers.Length ? buffers[size] ??= new double[size] : new double[size];
        all[0] = code;
        values.CopyTo(all.AsSpan(1));
        return formula.RunDouble(all);
    }

    /// <summary>Evaluates an already compiled decimal formula without allocating input arrays.</summary>
    public static decimal Run(Formula formula, decimal code, ReadOnlySpan<decimal> values)
    {
        var buffers = _buffers ??= new decimal[32][];
        int size = values.Length + 1;
        var all = size < buffers.Length ? buffers[size] ??= new decimal[size] : new decimal[size];
        all[0] = code;
        values.CopyTo(all.AsSpan(1));
        return formula.Run(all);
    }

    /// <summary>Evaluates <paramref name="id"/> in decimals if overridden, or returns <paramref name="code"/> immediately.</summary>
    public static decimal Of(string id, decimal code, IReadOnlyList<string> names, ReadOnlySpan<decimal> values,
        LeagueRuntime? league = null)
    {
        if (For(id, names, inDoubles: false, league) is not { } formula) return code;
        try { return Run(formula, code, values); }
        catch (OverflowException) { return code; }
    }

    /// <summary>Evaluates <paramref name="id"/> in doubles if overridden, or returns <paramref name="code"/> immediately.</summary>
    public static double OfDouble(string id, double code, IReadOnlyList<string> names, ReadOnlySpan<double> values,
        LeagueRuntime? league = null)
    {
        if (For(id, names, inDoubles: true, league) is not { } formula) return code;
        double result = RunDouble(formula, code, values);
        return double.IsFinite(result) ? result : code;
    }
}
