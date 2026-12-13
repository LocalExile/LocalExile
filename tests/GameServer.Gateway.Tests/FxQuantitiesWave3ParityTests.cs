using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class FxQuantitiesWave3ParityTests : IDisposable
{
    readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"fx-wave3-parity-{Guid.NewGuid():N}");

    public FxQuantitiesWave3ParityTests()
    {
        Directory.CreateDirectory(_tempDir);
        Quantities.Reset();
    }

    public void Dispose()
    {
        Quantities.Reset();
        try { Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
    }

    sealed record QuantityRow(string Id, string FormulaMode, string Takes, string Origin, string Note, string Expression);

    Dictionary<string, QuantityRow> LoadShippedQuantities()
    {
        using var db = SqlUpdater.Open(Path.Combine(_tempDir, "world.db"));
        SqlUpdater.Update(db, "world", Path.Combine(Directory.GetCurrentDirectory(), "sql"), _ => { });
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id, formula, takes, coalesce(origin, ''), note, coalesce(expression, '') FROM fx_quantities ORDER BY id";
        using var reader = cmd.ExecuteReader();
        var rows = new Dictionary<string, QuantityRow>(StringComparer.Ordinal);
        while (reader.Read())
        {
            string id = reader.GetString(0);
            rows[id] = new(id, reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5));
        }
        return rows;
    }

    static string? FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "GameServer.slnx")))
                return dir.FullName;
        return null;
    }

    static string[] ParseTakesNames(string takes)
    {
        var sb = new StringBuilder(takes.Length);
        int depth = 0;
        foreach (char c in takes)
        {
            if (c == '(') { depth++; continue; }
            if (c == ')') { if (depth > 0) depth--; continue; }
            if (depth == 0) sb.Append(c);
        }
        var names = new List<string> { "code" };
        string rest = sb.ToString().Trim();
        int semi = rest.IndexOf(';');
        if (semi >= 0) rest = rest[(semi + 1)..];
        foreach (string part in rest.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (part.Length > 0 && part != "code") names.Add(part);
        return [.. names];
    }

    [Fact]
    public void Wave3_sql_is_idempotent_keeps_code_mode_and_compiles_all_803_rows()
    {
        string? root = FindRepoRoot();
        Assert.NotNull(root);
        string wave3Sql = Path.Combine(root, "sql", "updates", "pending_world", "01_fx_quantities_wave3_complete.sql");
        Assert.True(File.Exists(wave3Sql), $"Missing migration: {wave3Sql}");

        using (var db = SqlUpdater.Open(Path.Combine(_tempDir, "double_apply.db")))
        {
            SqlUpdater.Update(db, "world", Path.Combine(root, "sql"), _ => { });
            using var count1 = db.CreateCommand();
            count1.CommandText = "SELECT count(*) FROM fx_quantities";
            long firstCount = Convert.ToInt64(count1.ExecuteScalar());
            Assert.Equal(803, firstCount);

            // Re-applying pending migration must remain completely idempotent.
            using var cmd = db.CreateCommand();
            cmd.CommandText = File.ReadAllText(wave3Sql);
            cmd.ExecuteNonQuery();

            using var count2 = db.CreateCommand();
            count2.CommandText = "SELECT count(*) FROM fx_quantities";
            Assert.Equal(firstCount, Convert.ToInt64(count2.ExecuteScalar()));
        }

        var rows = LoadShippedQuantities();
        Assert.Equal(803, rows.Count);
        foreach (var row in rows.Values)
        {
            Assert.Equal("code", row.FormulaMode);
            Assert.False(string.IsNullOrWhiteSpace(row.Expression), $"Blank expression for {row.Id}");
            string[] names = ParseTakesNames(row.Takes);
            Assert.NotNull(Formula.Compile(row.Expression, names, inDoubles: false));
            Assert.NotNull(Formula.Compile(row.Expression, names, inDoubles: true));
        }
    }

    [Fact]
    public void Newly_wired_gateway_formulas_match_code_over_1000_trials()
    {
        var rows = LoadShippedQuantities();
        var activeMap = rows.ToDictionary(kv => kv.Key, kv => kv.Value.Expression, StringComparer.Ordinal);
        Quantities.Validate(activeMap);

        var rng = new Random(909);
        const int trials = 1000;

        var stunInputs = new (int Dmg, uint Life, double PhysShare, bool Melee)[trials];
        var effInputs = new (double Dmg, double Thresh, double Mods, int Cap, int Min)[trials];
        var poisonParams = new (double Now, double Sec, double Rate, double Dps, double Factor)[trials];
        var impaleStats = new (Dictionary<uint, int> Stats, bool Attack, bool Crit)[trials];

        for (int i = 0; i < trials; i++)
        {
            stunInputs[i] = (rng.Next(1, 10_000), (uint)rng.Next(500, 12_000), rng.NextDouble(), (i & 1) == 0);
            effInputs[i] = (rng.NextDouble() * 8000, rng.Next(100, 5000), 0.5 + rng.NextDouble() * 2.0, rng.Next(20, 75), rng.Next(0, 15));
            poisonParams[i] = (rng.NextDouble() * 50, 0.5 + rng.NextDouble() * 6.0, 0.5 + rng.NextDouble() * 1.5, 10 + rng.NextDouble() * 500, 0.25 + rng.NextDouble() * 2.0);
            impaleStats[i] = (new Dictionary<uint, int>
            {
                [Stat.ImpaleOnHitPctChance] = rng.Next(0, 110),
                [Stat.ImpaledDebuffNumberOfReflectedHits] = rng.Next(0, 5),
                [Stat.ImpaledDebuffDurationPlusPct] = rng.Next(-40, 120),
            }, (i & 1) == 0, i % 3 == 0);
        }

        var expStun = new double[trials];
        var expEff = new int[trials];
        var expPoisonRem = new double[trials];
        var expPoisonAdv = new int[trials];
        var expImpale = new (int Chance, int Hits, double Dur)[trials];
        var expImpaleStored = new double[trials];

        var catalog = new StatCatalog();
        for (int i = 0; i < trials; i++)
        {
            var s = stunInputs[i];
            expStun[i] = PlayerHitRecovery.Chance(s.Dmg, s.Life, _ => 0, new(s.Melee, s.PhysShare));
            var e = effInputs[i];
            expEff[i] = MonsterElementalAilments.Effectiveness(e.Dmg, e.Thresh, e.Mods, e.Cap, e.Min);

            var p = poisonParams[i];
            var mp = new MonsterPoisons();
            mp.SetExpiryRate(p.Now, p.Rate);
            mp.Add(p.Now, p.Dps, p.Sec);
            expPoisonRem[i] = mp.RemainingAtDeath(p.Now + p.Sec * 0.25)?.Remaining ?? 0;
            expPoisonAdv[i] = mp.Advance(p.Now + p.Sec * 0.5, p.Factor);

            var im = impaleStats[i];
            var set = ImpaleStats.From(im.Stats, catalog, im.Attack, critical: im.Crit);
            expImpale[i] = (set.Chance, set.Hits, set.Duration);
            var ist = new ImpaleState();
            ist.Apply(1000, p.Now, 25, set.Hits, set.Duration);
            expImpaleStored[i] = ist.Bonus;
        }

        using (Quantities.SetScoped(activeMap))
        {
            for (int i = 0; i < trials; i++)
            {
                var s = stunInputs[i];
                Assert.Equal(expStun[i], PlayerHitRecovery.Chance(s.Dmg, s.Life, _ => 0, new(s.Melee, s.PhysShare)), 1e-10);
                var e = effInputs[i];
                Assert.Equal(expEff[i], MonsterElementalAilments.Effectiveness(e.Dmg, e.Thresh, e.Mods, e.Cap, e.Min));

                var p = poisonParams[i];
                var mp = new MonsterPoisons();
                mp.SetExpiryRate(p.Now, p.Rate);
                mp.Add(p.Now, p.Dps, p.Sec);
                Assert.Equal(expPoisonRem[i], mp.RemainingAtDeath(p.Now + p.Sec * 0.25)?.Remaining ?? 0, 1e-9);
                Assert.Equal(expPoisonAdv[i], mp.Advance(p.Now + p.Sec * 0.5, p.Factor));

                var im = impaleStats[i];
                var set = ImpaleStats.From(im.Stats, catalog, im.Attack, critical: im.Crit);
                Assert.Equal(expImpale[i].Chance, set.Chance);
                Assert.Equal(expImpale[i].Hits, set.Hits);
                Assert.Equal(expImpale[i].Dur, set.Duration, 1e-10);
                var ist = new ImpaleState();
                ist.Apply(1000, p.Now, 25, set.Hits, set.Duration);
                Assert.Equal(expImpaleStored[i], ist.Bonus, 1e-10);
            }
        }

        // Verify formula override actually changes runtime constant calculation, then reverts cleanly.
        using (Quantities.SetScoped(new Dictionary<string, string> { ["impale_stored_damage_%"] = "25" }))
        {
            var ist = new ImpaleState();
            ist.Apply(1000, 0, 0);
            Assert.Equal(250d, ist.Bonus, 1e-10);
        }
        var baselineImpale = new ImpaleState();
        baselineImpale.Apply(1000, 0, 0);
        Assert.Equal(100d, baselineImpale.Bonus, 1e-10);
    }

    sealed class SharedGatewayLoadContext(string name) : AssemblyLoadContext(name, isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) =>
            Default.Assemblies.FirstOrDefault(a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Game_bridge_and_leech_formulas_match_code_and_respect_league_isolation()
    {
        string? root = FindRepoRoot();
        Assert.NotNull(root);
        string gameDll = Path.Combine(root, "Modules", "Core", "Game", "bin", "game.dll");
        Assert.True(File.Exists(gameDll), $"Expected compiled game module at {gameDll}");

        var rows = LoadShippedQuantities();
        var activeMap = rows.ToDictionary(kv => kv.Key, kv => kv.Value.Expression, StringComparer.Ordinal);
        Quantities.Validate(activeMap);

        var alc = new SharedGatewayLoadContext("fx-wave3-game-probe");
        try
        {
            var asm = alc.LoadFromAssemblyPath(gameDll);
            string[] bridgeTypes =
            [
                "QuantityFormulaBridge",
                "LeagueFormulaBridge",
                "CombatFormulaBridge",
                "ContentFormulaBridge",
            ];

            var methods = bridgeTypes
                .Select(n => asm.GetType(n))
                .Where(t => t is not null)
                .SelectMany(t => t!.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                .Where(m => m.Name.StartsWith("Compute", StringComparison.Ordinal)
                    && !m.GetParameters().Any(p => !IsSimpleNumericOrBool(p.ParameterType)))
                .OrderBy(m => $"{m.DeclaringType!.Name}.{m.Name}", StringComparer.Ordinal)
                .ToArray();

            Assert.Equal(282, methods.Length);

            var rng = new Random(2026);
            int checkedCases = 0;

            foreach (var method in methods)
            {
                var parms = method.GetParameters();
                for (int sample = 0; sample < 6; sample++)
                {
                    object?[] args = new object?[parms.Length];
                    for (int p = 0; p < parms.Length; p++)
                        args[p] = SampleArg(parms[p].ParameterType, sample, rng);

                    object? expected = method.Invoke(null, args);
                    object? actual;
                    using (Quantities.SetScoped(activeMap))
                    {
                        actual = method.Invoke(null, args);
                    }

                    AssertMethodEqual(method, expected, actual, args);
                    checkedCases++;
                }
            }

            Assert.Equal(282 * 6, checkedCases);

            // Verify LeechRecoveryState override reactivity & parity
            var leechRecoveryType = asm.GetType("LeechRecoveryState")!;
            var leechState = Activator.CreateInstance(leechRecoveryType)!;
            var grantMethod = leechRecoveryType.GetMethod("Grant", [typeof(double), typeof(double), typeof(uint), typeof(double), typeof(double), typeof(bool)])!;
            var untilMethod = leechRecoveryType.GetMethod("Until", [typeof(double)])!;
            grantMethod.Invoke(leechState, [0d, 100d, 1000u, 200d, 0d, true]);
            double? baselineUntil = (double?)untilMethod.Invoke(leechState, [0d]);
            using (Quantities.SetScoped(activeMap))
            {
                var leechParity = Activator.CreateInstance(leechRecoveryType)!;
                grantMethod.Invoke(leechParity, [0d, 100d, 1000u, 200d, 0d, true]);
                Assert.Equal(baselineUntil!.Value, (double?)untilMethod.Invoke(leechParity, [0d]) ?? 0d, 1e-10);
            }
            using (Quantities.SetScoped(new Dictionary<string, string> { ["leech_instance_rate_%_per_second"] = "10" }))
            {
                var leechScaled = Activator.CreateInstance(leechRecoveryType)!;
                grantMethod.Invoke(leechScaled, [0d, 100d, 1000u, 200d, 0d, true]);
                Assert.Equal(1.0d, (double?)untilMethod.Invoke(leechScaled, [0d]) ?? 0d, 1e-10);
            }

            // Verify league-scoped formula override on Game bridge isolates per LeagueRuntime and restores on dispose.
            var bridgeType = asm.GetType("ContentFormulaBridge")!;
            var delvePack = bridgeType.GetMethod("ComputeDelvePackMultiplierLive", BindingFlags.Public | BindingFlags.Static)!;
            Assert.Equal(1.49d, (double)delvePack.Invoke(null, [50])!, 1e-10);
            var leagueA = new LeagueRuntime(new League("Wave3A", "Standard", false, false), ImmutableHashSet.Create("ModWave3"));
            var leagueB = new LeagueRuntime(new League("Wave3B", "Standard", false, false), ImmutableHashSet<string>.Empty);
            using (Quantities.SetScoped("ModWave3", new Dictionary<string, string> { ["wave18_delve_pack_mult_live"] = "7.5" }))
            {
                Assert.Equal(7.5d, Quantities.OfDouble("wave18_delve_pack_mult_live", 1.0d, ["depth"], [50], leagueA), 1e-10);
                Assert.Equal(1.0d, Quantities.OfDouble("wave18_delve_pack_mult_live", 1.0d, ["depth"], [50], leagueB), 1e-10);
                Assert.Equal(7.5d, (double)delvePack.Invoke(null, [50])!, 1e-10);
            }
            GameEventOwners.Release("ModWave3", GameEventOwners.RankOf("ModWave3"));
            Assert.Equal(1.49d, (double)delvePack.Invoke(null, [50])!, 1e-10);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Fact]
    public void Combat_and_passive_module_56_formulas_match_code_over_200_trials()
    {
        var rows = LoadShippedQuantities();
        var activeMap = rows.ToDictionary(kv => kv.Key, kv => kv.Value.Expression, StringComparer.Ordinal);
        Quantities.Validate(activeMap);
        var rng = new Random(5656);

        using (Quantities.SetScoped(activeMap))
        {
            for (int i = 0; i < 200; i++)
            {
                uint maxLife = (uint)rng.Next(0, 10_000);
                uint maxEs = (uint)rng.Next(0, 10_000);
                uint maxMana = (uint)rng.Next(0, 10_000);
                int pct = rng.Next(-50, 250);
                int per = rng.Next(0, 20);
                int count = rng.Next(0, 10);

                Assert.Equal((decimal)((long)maxLife * Math.Max(0, pct) / 100L),
                    Math.Clamp(Quantities.Of("blood_phylactery_max", 0m, ["max_life", "max_pct"], [maxLife, pct]), 0m, int.MaxValue));
                Assert.Equal((decimal)((long)(Math.Max(0, pct) / 20) * per),
                    Math.Clamp(Quantities.Of("blood_phylactery_gain", 0m, ["life_spent", "per_20"], [pct, per]), 0m, int.MaxValue));
                Assert.Equal((decimal)((long)Math.Max(0, pct) * (per - 10)),
                    Quantities.Of("farewell_herald_reserved_more_pct", 0m, ["reserved_pct", "per_1_pct"], [pct, per - 10]));
                Assert.Equal((decimal)((long)Math.Max(0, pct) * Math.Max(0, per) / 100L),
                    Quantities.Of("unlight_silhouette_added_chaos", 0m, ["life_cost", "pct"], [pct, per]));
                Assert.Equal((decimal)((long)maxLife * Math.Max(0, pct) / 100L),
                    Quantities.Of("corpse_mastery_life_recovery", 0m, ["max_life", "pct"], [maxLife, pct]));
                Assert.Equal((decimal)Math.Clamp((long)Math.Max(0, per) * count, 0, 100),
                    Quantities.Of("ailment_types_double_damage_chance", 0m, ["per_ailment_pct", "ailment_count"], [per, count]));
                Assert.Equal(maxLife * Math.Max(0d, pct) / 6000d,
                    Quantities.OfDouble("wave11_life_degen_per_second", 0d, ["max_life", "pct_per_min", "in_grace"], [maxLife, pct, 0]), 1e-8);
                Assert.Equal(maxEs * Math.Max(0d, pct) / 6000d,
                    Quantities.OfDouble("wave11_es_degen_per_second", 0d, ["max_es", "pct_per_min", "in_grace"], [maxEs, pct, 0]), 1e-8);
                Assert.Equal(0d, Quantities.OfDouble("wave11_life_degen_per_second", 99d, ["max_life", "pct_per_min", "in_grace"], [maxLife, pct, 1]));
                Assert.Equal((decimal)((long)maxMana * 10L / 100L),
                    Quantities.Of("wave11_lose_10pct_max_mana", 0m, ["max_mana"], [maxMana]));
                Assert.Equal(Math.Max(0d, (double)maxLife + maxEs) * Math.Max(0, pct) / 100d,
                    Quantities.OfDouble("wave12_armour_evasion_regen_life", 0d, ["armour", "evasion", "pct"], [maxLife, maxEs, pct]), 1e-6);
                Assert.Equal((decimal)((long)maxLife * Math.Clamp(pct, 0, 100) / 100L),
                    Quantities.Of("wave12_chaos_skill_self_loss", 0m, ["pool", "pct"], [maxLife, pct]));
                Assert.Equal((decimal)Math.Clamp((long)Math.Max(0, per) * count, 0, 10),
                    Quantities.Of("wave12_mine_aura_damage_taken_pct", 0m, ["per_mine", "active_mines"], [per, count]));
                Assert.Equal((decimal)Math.Clamp((long)Math.Min(0, -per) * count, -10, 0),
                    Quantities.Of("wave12_mine_aura_enemy_damage_pct", 0m, ["per_mine", "active_mines"], [-per, count]));
                Assert.Equal((decimal)((Math.Max(0, pct) / 5) * per),
                    Quantities.Of("wave12_warcry_rage_from_power", 0m, ["power", "per_5"], [pct, per]));
                Assert.Equal(pct <= 0 ? 0m : (decimal)Math.Clamp((long)pct * Math.Max(0, 100 + per) / 100L, 1, int.MaxValue),
                    pct <= 0 ? 0m : Quantities.Of("wave13_corpse_spawn_life", 0m, ["base_life", "inc_pct"], [pct, per]));
                Assert.Equal((decimal)Math.Max(0L, (long)Math.Max(0, pct) + per + count + 10),
                    Quantities.Of("omniscience_total_value", 0m, ["base_omni", "added_omni", "str", "dex", "intel"], [Math.Max(0, pct), per, count, 10, 0]));
                Assert.Equal((decimal)((Math.Max(0, pct) / 15) * per),
                    Quantities.Of("omniscience_step_bonus", 0m, ["total_omni", "per_15"], [Math.Max(0, pct), per]));
            }
        }
    }

    static bool IsSimpleNumericOrBool(Type t) =>
        t == typeof(int) || t == typeof(uint) || t == typeof(long) || t == typeof(double) || t == typeof(float) || t == typeof(bool);

    static object SampleArg(Type t, int sample, Random rng)
    {
        if (t == typeof(bool)) return (sample & 1) == 1;
        if (t == typeof(int))
            return sample switch { 0 => 0, 1 => 1, 2 => -25, 3 => 100, _ => rng.Next(-100, 5000) };
        if (t == typeof(uint))
            return sample switch { 0 => 0u, 1 => 1u, 2 => 100u, _ => (uint)rng.Next(0, 10_000) };
        if (t == typeof(long))
            return sample switch { 0 => 0L, 1 => 100L, 2 => -50L, _ => (long)rng.Next(-200, 10_000) };
        if (t == typeof(double))
            return sample switch { 0 => 0d, 1 => 1d, 2 => 50.5d, _ => rng.NextDouble() * 5000d };
        if (t == typeof(float))
            return sample switch { 0 => 0f, 1 => 0.5f, _ => (float)(rng.NextDouble() * 100d) };
        throw new NotSupportedException(t.FullName);
    }

    static void AssertMethodEqual(MethodInfo method, object? expected, object? actual, object?[] args)
    {
        string argText = string.Join(", ", args.Select(a => a?.ToString() ?? "null"));
        if (expected is double ed && actual is double ad)
        {
            Assert.True(Math.Abs(ed - ad) <= 1e-6 * Math.Max(1.0, Math.Abs(ed)),
                $"{method.DeclaringType!.Name}.{method.Name}({argText}): expected {ed}, got {ad}");
            return;
        }
        if (expected is float ef && actual is float af)
        {
            Assert.True(MathF.Abs(ef - af) <= 1e-4f * MathF.Max(1f, MathF.Abs(ef)),
                $"{method.DeclaringType!.Name}.{method.Name}({argText}): expected {ef}, got {af}");
            return;
        }
        Assert.True(Equals(expected, actual),
            $"{method.DeclaringType!.Name}.{method.Name}({argText}): expected {expected}, got {actual}");
    }
}
