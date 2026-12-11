/// <summary>
/// Makes loot data that is wrong or missing visible: one <c>[drops]</c> line per table and data revision for rows whose
/// id the catalogues do not know, and one line per (category, level band) when a roll falls back to a substitute pool.
/// One instance belongs to one pool state (one data revision), so nothing repeats per kill.
/// </summary>
sealed class DropDataDiagnostics
{
    const int Bands = 11; // level / 10: 0..100
    long _fallbackSeen;

    /// <summary>Logs the first time a (category, level band) rolls its substitute pool; a flag test otherwise.</summary>
    public void Fallback(string category, int level, string reason)
    {
        int band = Math.Clamp(level, 0, 100) / 10;
        long bit = 1L << ((category == "card" ? 0 : 1) * Bands + band);
        if ((Volatile.Read(ref _fallbackSeen) & bit) != 0 || (Interlocked.Or(ref _fallbackSeen, bit) & bit) != 0) return;
        Console.WriteLine($"[drops] {category}: {reason} at level {band * 10}-{Math.Min(100, band * 10 + 9)}, rolling the substitute pool");
    }

    int _mapWeightLogged;

    /// <summary>A core unique map without a <c>unique_weights</c> row takes the default weight; logged once per data revision (this instance).</summary>
    public void CoreUniqueMapDefaultWeight(string name, double weight)
    {
        if (Interlocked.Exchange(ref _mapWeightLogged, 1) != 0) return;
        Console.WriteLine($"[drops] unique_weights: core unique maps without a weight row use the default weight {weight.ToString(System.Globalization.CultureInfo.InvariantCulture)} (first: {name})");
    }

    /// <summary>Collects the unknown ids of one table and logs them once.</summary>
    public sealed class Skips(string table)
    {
        int _count;
        readonly List<string> _first = [];

        public void Add(string id)
        {
            _count++;
            if (_first.Count < 5) _first.Add(id);
        }

        public void Log()
        {
            if (_count > 0)
                Console.WriteLine($"[drops] {table}: {_count} row(s) skipped (unknown or unsupported id): {string.Join(", ", _first)}");
        }
    }
}
