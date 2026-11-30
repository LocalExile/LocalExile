using GameServer.Core;

namespace GameServer.Modules.Ultimatum;

public static class UltimatumTables
{
    public const string Trialmaster = "Metadata/NPC/League/Ultimatum/UltimatumNPC";
    public const string Boss = "Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterBoss";
    public const string ItemisedTrial = "Metadata/Items/Ultimatum/ItemisedTrial";
    public sealed record Encounter(byte Row, ushort Hash, string Id, int Kind);
    public sealed record Modifier(int Row, ushort Hash, string Id, IReadOnlyList<int> Mods,
        int? Previous, IReadOnlyList<int> Types);

    public static IReadOnlyList<Encounter> Encounters { get; private set; } = [];
    public static IReadOnlyList<Modifier> Modifiers { get; private set; } = [];
    public static IReadOnlyList<Modifier> MonsterChoices { get; private set; } = [];
    public static IReadOnlyList<MonsterCatalog.Variety> Monsters { get; private set; } = [];
    public static IReadOnlyList<MonsterCatalog.Variety> Defenders { get; private set; } = [];

    /// <summary>Matching Vaal encounter rows use the implemented Vaal Guard population.</summary>
    public static Encounter? PickEncounter(Random rng, Func<string, int> stat)
    {
        string[] names = ["exterminate", "survival", "defense", "conquer"];
        var pool = Encounters.Where(e => e.Id is "BasicWavesVaal" or "TimedSurvivalWavesVaal" or "DefenseVaal" or "CaptureVaal")
            .Select(e => (Encounter: e, Weight: Math.Clamp(100L + stat($"map_ultimatum_{names[e.Kind]}_encounter_chance_+%"), 0, int.MaxValue))).ToArray();
        long total = pool.Sum(e => e.Weight);
        if (total == 0) return null;
        long roll = rng.NextInt64(total);
        foreach (var e in pool) if ((roll -= e.Weight) < 0) return e.Encounter;
        return null;
    }

    public static void LoadData()
    {
        Encounters = [.. ClientTables.TableOrEmpty("UltimatumEncounters")
            .Where(r => r.Index <= byte.MaxValue)
            .Select(r => new Encounter((byte)r.Index, (ushort)r.Int("HASH16"), r.Text("Id") ?? "", r.Int("Type")))];
        Modifiers = [.. ClientTables.TableOrEmpty("UltimatumModifiers")
            .Select(r => new Modifier(r.Index, (ushort)r.Int("HASH16"), r.Text("Id") ?? "", r.Ints("ExtraMods"),
                r.IntOrNull("PreviousTier"), r.Ints("Types")))];
        // These choices are ordinary monster modifiers. Daemon and player-buff choices need their own executors.
        MonsterChoices = [.. Modifiers.Where(m => m.Id.StartsWith("Monster", StringComparison.Ordinal)
            && m.Mods.Count > 0 && m.Mods.All(row => Items.Mods.Row(row) is { } mod
                && mod.Stats.All(s => MonsterModCatalog.Modelled.Contains(s.Id) || s.Id == Stat.Of("resist_all_%"))))];
        Monsters = [.. ClientTables.TableOrEmpty("MonsterVarieties")
            .Where(r => r.TextOrNull("Id") is { } id && id.StartsWith("Metadata/Monsters/LeagueUltimatum/Guard/", StringComparison.Ordinal)
                && !new[] { "Spectre", "AllFlame", "Weak", "Clone", "Ruin" }.Any(s => id.Contains(s, StringComparison.OrdinalIgnoreCase)))
            .Select(r => global::Game.Monsters.Find(r.Text("Id") ?? "")).OfType<MonsterCatalog.Variety>().Where(m => m.Supported).ToArray()];
        Defenders = [.. Monsters.Where(m => m.Id.EndsWith("/GuardSpear_", StringComparison.Ordinal)
            || m.Id.EndsWith("/GuardDaggers", StringComparison.Ordinal))];
    }

    public static Modifier? Find(ushort hash) => Modifiers.FirstOrDefault(m => m.Hash == hash);

    /// <summary>Retained state uses stable hashes; the native message addresses zero-based table rows.</summary>
    public static IReadOnlyList<ushort> WireRows(IReadOnlyList<ushort> hashes) =>
        [.. hashes.Select(hash => checked((ushort)(Find(hash)?.Row ?? throw new InvalidOperationException("Unknown Ultimatum modifier"))))];

    public static IReadOnlyList<int> WaveMods(int wave) =>
        Modifiers.FirstOrDefault(m => m.Id == $"UltimatumWave{wave}MonsterDamageLife")?.Mods ?? [];

    public static IReadOnlyList<ushort> Offers(IReadOnlyList<ushort> active, int seed, int wave)
    {
        var used = active.ToHashSet();
        var rng = new Random(unchecked(seed ^ wave * 0x554c5449));
        return [.. MonsterChoices.Where(m => !used.Contains(m.Hash)
                && (m.Previous is null || Modifiers.Any(previous => previous.Row == m.Previous && used.Contains(previous.Hash))))
            .OrderBy(_ => rng.Next()).Take(3).Select(m => m.Hash)];
    }
}
